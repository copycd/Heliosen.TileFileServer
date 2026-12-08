using Heliosen.TileFileServer.Configuration;
using Heliosen.TileFileServer.Tiles;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Heliosen.TileFileServer.Layers;

/// <summary>
/// 루트 밑의 파일을 **일반 웹 서버처럼** 내보낸다. URL 경로가 곧 파일 경로다.
///
/// 레이어 목록에 담지 않는다. 파일은 요청이 올 때 디스크에서 바로 찾으면 되므로
/// 미리 폴더를 훑어 이름을 모아둘 이유가 없다(그게 재훑기 비용의 대부분이었다).
/// 그래서 이건 레이어가 아니라 루트 하나짜리 정적 파일 서버다.
///
/// 바이트를 읽어서 넘기지 않고 **파일 경로만** 넘긴다.
/// 그러면 ASP.NET 이 커널 sendfile 로 바로 내보내므로 파일 내용이 관리 힙을 거치지 않는다.
/// 단 ETag / Last-Modified 는 직접 만들어 넘겨야 한다(Results.File 은 채워주지 않는다).
///
/// 예외는 <see cref="TileServerOptions.GzipFolders"/> 로 켠 폴더(기본 3dtiles) 밑의 압축할 만한 파일이다.
/// 이건 읽어서 gzip 으로 압축해 내보내고, 압축본은 gzip 캐시에 둔다.
/// </summary>
internal sealed class RootFileServer
{
    /// <summary>
    /// 이보다 큰 파일은 gzip 폴더 밑이라도 압축하지 않고 그대로(sendfile) 내보낸다.
    /// 압축하려면 파일 전체를 메모리로 읽어야 하므로, 큰 파일이 한꺼번에 몰릴 때 메모리를 지키려는 상한이다.
    /// 3D Tiles 조각(glb/b3dm)과 tileset.json 은 보통 수 MB 이하라 걸리지 않는다.
    /// </summary>
    private const long MaxGzipFileBytes = 64L * 1024 * 1024;

    /// <summary>경로에 들어오면 안 되는 문자들. SearchValues 는 벡터화되어 있어 문자 하나씩 보는 것보다 빠르다.</summary>
    private static readonly System.Buffers.SearchValues<char> ForbiddenChars =
        System.Buffers.SearchValues.Create("\0|*?<>\"");

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string _root;

    /// <summary>루트 밖으로 나가는지 검사할 때 쓸 접두사. 뒤에 구분자를 붙여둔다.</summary>
    private readonly string _rootPrefix;

    private readonly TileServerOptions _options;
    private readonly GzipTileCache _gzipCache;

    public RootFileServer(string root, TileServerOptions options, GzipTileCache gzipCache)
    {
        _options = options;
        _gzipCache = gzipCache;
        _root = Path.GetFullPath(root);
        _rootPrefix = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
    }

    public string Root => _root;

    /// <summary>
    /// URL 경로를 그대로 파일로 찾는다. 없으면 null.
    /// acceptEncoding 은 요청의 Accept-Encoding 헤더 그대로다. gzip 제외 폴더에서만 들여다본다.
    /// </summary>
    public TilePayload? TryGet(string relativePath, StringValues acceptEncoding)
    {
        var full = ResolveSafePath(relativePath);
        if (full is null)
            return null;

        // File.Exists 로 확인하고 다시 stat 하면 syscall 이 두 번이다. FileInfo 한 번으로 끝낸다.
        var info = new FileInfo(full);
        if (!info.Exists)
            return null;

        // HTTP 날짜 헤더는 초 단위다. 밀리초를 남겨두면 If-Modified-Since 비교가 영원히 안 맞아서
        // 304 가 한 번도 안 나간다.
        var utc = info.LastWriteTimeUtc;
        var lastModified = new DateTimeOffset(utc, TimeSpan.Zero)
            .AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));

        var contentType = TileFormat.ContentTypeForPath(relativePath);

        // 바이트를 읽지 않으므로 gzip 매직 넘버를 볼 수 없다. nginx 관례대로 .gz 접미사로만 판단한다.
        var namedGzip = relativePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

        if (!namedGzip && ShouldGzip(relativePath, contentType, info.Length))
        {
            // gzip 제외 폴더(GzipExcludeLayers)는 클라이언트가 요청할 때만 gzip 이다.
            if (!_options.IsGzipExcluded(relativePath))
                return GzippedFile(full, info, contentType, lastModified, varyAcceptEncoding: false);

            return TileFormat.AcceptsGzip(acceptEncoding)
                ? GzippedFile(full, info, contentType, lastModified, varyAcceptEncoding: true)
                : IdentityFile(full, info, contentType, lastModified);
        }

        return new TilePayload
        {
            PhysicalPath = full,
            ContentType = contentType,
            ContentEncoding = namedGzip ? "gzip" : null,

            // 방식은 정적 파일 미들웨어와 같다: (수정시각, 길이).
            LastModified = lastModified,
            ETag = MakeETag(lastModified, info.Length),
        };
    }

    /// <summary>
    /// gzip 제외 폴더에 gzip 을 요청하지 않은 클라이언트가 왔다. 압축하지 않은 원본을 보낸다.
    ///
    /// 미리 gzip 으로 저장해 둔 파일(확장자는 .glb 그대로)이면 풀어서 보낸다.
    /// 그걸 알려고 첫 3바이트만 읽으므로, 보통의 파일은 그대로 sendfile 로 나간다.
    /// </summary>
    private static TilePayload? IdentityFile(string full, FileInfo info, string contentType, DateTimeOffset lastModified)
    {
        byte[]? stored = null;
        try
        {
            if (StartsWithGzip(full))
                stored = File.ReadAllBytes(full);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // stat 과 읽기 사이에 지워졌다(교체 배포 중). 없는 파일로 처리한다.
            return null;
        }

        if (stored is null)
        {
            return new TilePayload
            {
                PhysicalPath = full,
                ContentType = contentType,
                LastModified = lastModified,
                ETag = MakeETag(lastModified, info.Length),
                VaryAcceptEncoding = true,
            };
        }

        return new TilePayload
        {
            Bytes = TileFormat.Gunzip(stored),
            ContentType = contentType,
            LastModified = lastModified,

            // 저장된 gzip 과 다른 표현이라 ETag 도 다르게 한다.
            ETag = MakeETag(lastModified, info.Length, "-gunzip"),
            VaryAcceptEncoding = true,
        };
    }

    /// <summary>파일 앞 3바이트가 gzip 매직 넘버인지. 파일 전체를 읽지 않는다.</summary>
    private static bool StartsWithGzip(string full)
    {
        Span<byte> head = stackalloc byte[3];

        // bufferSize 1 은 버퍼를 쓰지 않는다는 뜻이다. 3바이트 읽자고 4 KB 버퍼를 잡을 이유가 없다.
        using var stream = new FileStream(
            full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);

        return stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length
            && TileFormat.IsGzip(head);
    }

    /// <summary>gzip 폴더 밑이고, 이미지가 아니고, 메모리로 읽어도 되는 크기인지.</summary>
    private bool ShouldGzip(string relativePath, string contentType, long length) =>
        length <= MaxGzipFileBytes
        && TileFormat.IsCompressible(contentType)
        && _options.ResolveGzipFolder(relativePath) == true;

    /// <summary>
    /// 파일을 gzip 으로 내보낸다. RocksDB 레이어의 응답 압축과 같은 규칙이다:
    /// Accept-Encoding 과 무관하게 항상 gzip(gzip 제외 폴더는 요청했을 때만 여기 온다),
    /// 이미 gzip 으로 저장된 것은 다시 압축하지 않음.
    /// </summary>
    private TilePayload? GzippedFile(
        string full, FileInfo info, string contentType, DateTimeOffset lastModified, bool varyAcceptEncoding)
    {
        var ticks = info.LastWriteTimeUtc.Ticks;
        var length = info.Length;

        // 한 번 압축한 파일이면 디스크 읽기와 압축을 둘 다 건너뛴다.
        if (!_gzipCache.TryGetFile(full, ticks, length, out var compressed))
        {
            byte[] raw;
            try
            {
                raw = File.ReadAllBytes(full);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // stat 과 읽기 사이에 지워졌다(교체 배포 중). 없는 파일로 처리한다.
                return null;
            }

            // 확장자는 .glb/.json 그대로인데 내용은 gzip 으로 저장된 파일이 있다(미리 압축해 올리는 배포).
            // 또 압축하면 브라우저가 한 겹만 풀어서 Cesium 이 깨지므로, 그때는 저장된 그대로 내보낸다.
            compressed = TileFormat.IsGzip(raw) ? raw : TileFormat.Gzip(raw);
            _gzipCache.SetFile(full, ticks, length, compressed);
        }

        return new TilePayload
        {
            Bytes = compressed,
            ContentType = contentType,
            ContentEncoding = "gzip",
            LastModified = lastModified,

            // 원본(sendfile)과 다른 표현(content-coding)이라 ETag 도 달라야 한다.
            // 설정을 바꿔 압축을 껐다 켰을 때 클라이언트가 들고 있던 다른 표현으로 304 를 받지 않게 한다.
            ETag = MakeETag(lastModified, length, "-gz"),
            VaryAcceptEncoding = varyAcceptEncoding,
        };
    }

    /// <summary>(수정시각, 길이). variant 는 같은 파일의 다른 표현을 가른다: "-gz", "-gunzip".</summary>
    private static EntityTagHeaderValue MakeETag(DateTimeOffset lastModified, long length, string? variant = null) =>
        new($"\"{lastModified.ToFileTime():x}-{length:x}{variant}\"");

    /// <summary>
    /// 사용자가 준 상대경로를 루트 안쪽 절대경로로 바꾼다. 조금이라도 수상하면 null 이다.
    ///
    /// 경로 탈출은 이 서버에서 유일하게 남는 실질적 공격면이다.
    /// 문자 검사와 정규화 후 접두사 검사를 둘 다 한다.
    /// </summary>
    private string? ResolveSafePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        // 절대경로, UNC, 드라이브 지정, 상위 이동, 윈도우 대체 데이터 스트림을 먼저 끊는다.
        if (relativePath.Contains("..", StringComparison.Ordinal))
            return null;

        if (relativePath.Contains(':', StringComparison.Ordinal))
            return null;

        if (relativePath[0] is '/' or '\\')
            return null;

        if (relativePath.AsSpan().ContainsAny(ForbiddenChars))
            return null;

        // RocksDB 내부 파일은 절대 내보내지 않는다.
        //
        // 등록된 DB 폴더는 카탈로그가 먼저 가져가므로 여기까지 오지 않지만,
        // 복사가 덜 끝난 DB 나 MaxLayerDepth 보다 깊은 곳의 DB 는 등록되지 않은 채 남는다.
        // 그 폴더의 SST 를 그대로 내려받게 두면 DB 전체를 복원할 수 있다.
        if (IsRocksDbInternalFile(relativePath))
            return null;

        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(_root, relativePath));
        }
        catch
        {
            // 경로로 쓸 수 없는 입력. 예외를 밖으로 내보내지 않고 그냥 못 찾은 것으로 처리한다.
            return null;
        }

        // 정규화 뒤에도 반드시 루트 안이어야 한다. 심볼릭 링크 등으로 빠져나가는 경우까지 여기서 걸린다.
        if (!full.StartsWith(_rootPrefix, PathComparison))
            return null;

        return full;
    }

    /// <summary>RocksDB 가 쓰는 파일 이름인지. 파일 이름만 보므로 디스크를 건드리지 않는다.</summary>
    private static bool IsRocksDbInternalFile(string relativePath)
    {
        var name = Path.GetFileName(relativePath.AsSpan());

        if (name.IsEmpty)
            return false;

        return name.Equals("CURRENT", StringComparison.Ordinal)
            || name.Equals("LOCK", StringComparison.Ordinal)
            || name.Equals("IDENTITY", StringComparison.Ordinal)
            || name.StartsWith("LOG", StringComparison.Ordinal)
            || name.StartsWith("MANIFEST-", StringComparison.Ordinal)
            || name.StartsWith("OPTIONS-", StringComparison.Ordinal)
            || name.EndsWith(".sst", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".blob", StringComparison.OrdinalIgnoreCase);
    }
}
