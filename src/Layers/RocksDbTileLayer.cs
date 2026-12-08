using System.Text;
using DTB.RocksTileStore;
using Heliosen.TileFileServer.Configuration;
using Heliosen.TileFileServer.Tiles;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using RocksDbSharp;
using RocksStore = DTB.RocksTileStore.RocksTileStore;

namespace Heliosen.TileFileServer.Layers;

/// <summary>
/// DTB.RocksTileStore 로 만든 RocksDB 폴더 하나를 서비스한다.
///
/// 키는 레이어 루트 기준 상대경로다(타일이든 layer.json 이든 3D Tiles 조각이든).
/// 그래서 URL 에서 레이어 이름을 뗀 나머지가 그대로 키가 되고, 조회는 항상 한 번이다.
/// 좌표를 해석하지 않으므로 지도 유형마다 다른 경로 형식도 파일 폴더와 똑같이 서비스된다.
///
/// 예전 형식(타일 키 10바이트) DB 는 열지 않는다. 열기가 실패하면 그 레이어만 실패로 남고(503),
/// 로그와 /admin/layers 에 이유가 나온다. 경로 키 형식으로 다시 만들거나 변환해야 한다.
///
/// **조회 전용으로 연다(OpenReadOnly).** 이유가 두 가지다.
///  - 일반 Open 은 열기만 해도 원본을 바꾼다(WAL 복구, MANIFEST/CURRENT 재작성, LOG 회전).
///    서비스는 읽기만 하니 원본을 건드릴 이유가 없다.
///  - 일반 Open 은 폴더 락을 잡아서, 빌더가 아직 쓰고 있는 DB 를 열 수 없고
///    서버를 두 개 띄우지도 못한다. 조회 전용은 락을 잡지 않아 nginx 처럼 얼마든지 겹칠 수 있다.
///
/// 대신 조회 전용 핸들은 **열린 시점의 내용만 본다**. 열고 난 뒤에 빌더가 추가한 타일은 안 보인다.
/// 그래서 DB 를 갈아끼우면 카탈로그가 핸들을 다시 열어야 하고, 이 점이 ETag 를 싸게 만드는 근거도 된다
/// (핸들이 사는 동안 내용이 불변이므로 경로+길이만으로 강한 ETag 를 만들 수 있다).
/// </summary>
internal sealed class RocksDbTileLayer : ITileLayer
{
    private static long s_nextId;

    private readonly RocksDb _db;
    private readonly ReadOptions _readOptions;
    private readonly NegativeTileCache? _negative;
    private readonly GzipTileCache _gzipCache;

    /// <summary>
    /// 인스턴스 번호. gzip 캐시의 키로 쓴다.
    /// DB 를 다시 열면 번호가 바뀌므로 옛 DB 로 압축해둔 타일이 섞여 나가지 않는다.
    /// </summary>
    private readonly long _id = Interlocked.Increment(ref s_nextId);

    private readonly DateTimeOffset _lastModified;
    private readonly string _etagSeed;

    /// <summary>응답할 때 무엇을 gzip 으로 압축할지. 열 때 한 번 정한다.</summary>
    private readonly GzipMode _gzipMode;

    /// <summary>
    /// gzip 제외 레이어(GzipExcludeLayers)인지. 열 때 한 번 정한다.
    /// true 면 gzip 을 강제하지 않고 클라이언트가 Accept-Encoding 으로 요청할 때만 gzip 으로 보낸다.
    /// </summary>
    private readonly bool _gzipOnRequest;

    private enum GzipMode
    {
        /// <summary>압축하지 않는다.</summary>
        None,

        /// <summary>.terrain 만 (GzipTerrain 기본값).</summary>
        Terrain,

        /// <summary>이미지가 아닌 것 전부 (GzipLayers 에서 true 로 지정).</summary>
        All,
    }

    public string Name { get; }
    public string Source => "RocksDB";
    public string Path { get; }

    /// <summary>첫 타일의 확장자(jpg, terrain ...). 상태 표시용. 레벨 폴더가 없는 DB(3D Tiles 등)는 null.</summary>
    public string? TileExtension { get; }

    /// <summary>빌더가 넣어둔 "ContentsType" 값(TileRaster / TileTerrain / 3DTiles). 없을 수도 있다.</summary>
    public string? ContentsType { get; }

    private RocksDbTileLayer(
        string name,
        string path,
        RocksDb db,
        RocksDbEnvironment env,
        GzipTileCache gzipCache,
        TileServerOptions options)
    {
        Name = name;
        Path = path;
        _db = db;
        _gzipCache = gzipCache;
        _readOptions = env.CreateReadOptions();

        TileExtension = RocksStore.DetectTileExtension(db);
        ContentsType = ReadContentsType(db);
        _gzipMode = ResolveGzipMode(name, options);
        _gzipOnRequest = options.IsGzipExcluded(name);

        _negative = options.NegativeCacheEntries > 0
            ? new NegativeTileCache(options.NegativeCacheEntries)
            : null;

        // Last-Modified 는 DB 폴더의 마지막 쓰기 시각을 쓴다.
        // 폴더를 갈아끼우면 값이 바뀌므로 클라이언트 캐시가 자연히 무효화된다.
        _lastModified = ReadFolderTimestamp(path);

        // ETag 씨앗. (경로 + 폴더 시각) 으로 만들어서 같은 DB 를 다시 열면 같은 값이 나온다.
        // 즉 서버를 재시작해도 클라이언트가 들고 있던 캐시가 그대로 유효하다.
        _etagSeed = BuildETagSeed(path, _lastModified);
    }

    public static RocksDbTileLayer Open(
        string name,
        string path,
        RocksDbEnvironment env,
        GzipTileCache gzipCache,
        TileServerOptions options,
        ILogger log)
    {
        if (!RocksDBUtils.IsRocksDBDirectory(path))
            throw new DirectoryNotFoundException($"RocksDB 폴더가 아닙니다: {path}");

        var db = RocksDb.OpenReadOnly(env.CreateDbOptions(), path, errorIfLogFileExists: false);

        try
        {
            // 예전 형식이면 여기서 던진다. 경로로 찾으면 전부 404 가 나서 원인을 찾기 어렵기 때문이다.
            RocksStore.ThrowIfLegacyBinaryKeyDb(db, path);

            var layer = new RocksDbTileLayer(name, path, db, env, gzipCache, options);

            log.LogInformation(
                "RocksDB 레이어를 열었습니다(조회 전용). Layer={Layer} Format={Format} Gzip={Gzip}{GzipWhen} ContentsType={ContentsType} Path={Path}",
                name,
                layer.TileExtension ?? "-",
                layer._gzipMode,
                layer._gzipOnRequest ? "(요청 시만)" : "",
                layer.ContentsType ?? "-",
                path);

            return layer;
        }
        catch
        {
            // 생성자에서 실패하면 방금 연 핸들이 새어나간다. 확실히 닫고 던진다.
            db.Dispose();
            throw;
        }
    }

    public TilePayload? Get(string relativePath, StringValues acceptEncoding)
    {
        if (!RocksStore.TryNormalizeKey(relativePath, out var key))
            return null;

        if (_negative is not null && _negative.Contains(key))
            return null;

        var contentType = TileFormat.ContentTypeForPath(key);

        // gzip 제외 레이어는 클라이언트가 요청할 때만 gzip 이다.
        // jpg/png 처럼 어차피 압축하지 않는 것은 헤더를 볼 필요도, Vary 를 붙일 필요도 없다.
        var onRequest = _gzipOnRequest && TileFormat.IsCompressible(contentType);
        var clientGzip = !onRequest || TileFormat.AcceptsGzip(acceptEncoding);
        var gzip = clientGzip && ShouldGzip(key, contentType);

        // 한 번 압축해서 내보낸 타일이면 DB 조회와 압축을 둘 다 건너뛴다.
        if (gzip && _gzipCache.TryGet(_id, key, out var cached))
            return GzippedPayload(key, contentType, cached, onRequest);

        var bytes = ReadRaw(key);
        if (bytes is null)
        {
            _negative?.Add(key);
            return null;
        }

        // terrain(quantized-mesh) 은 빌더가 gzip 으로 기록하는 경우가 있다(writeGZipped).
        // 이때 Content-Encoding 을 안 붙이면 Cesium 이 압축된 바이트를 그대로 파싱하다 깨진다.
        // 반대로 압축이 아닌데 붙이면 브라우저가 에러를 낸다. 그래서 매직 넘버로 판단한다.
        // 이미지는 gzip 으로 감싸 저장하지 않으므로 검사도 건너뛴다.
        var storedGzip = TileFormat.IsCompressible(contentType) && TileFormat.IsGzip(bytes);

        // gzip 제외 레이어인데 클라이언트가 gzip 을 받지 않는다. gzip 으로 저장된 것은 풀어서 보낸다.
        // 다른 레이어는 저장된 gzip 을 그대로 보낸다(압축 안 된 원본이 없으므로. nginx gzip_static always).
        if (storedGzip && !clientGzip)
        {
            return new TilePayload
            {
                Bytes = TileFormat.Gunzip(bytes),
                ContentType = contentType,

                // 저장된 gzip 과 다른 표현이라 ETag 도 다르게 한다.
                ETag = MakeETag(key, bytes.Length, "-gunzip"),
                LastModified = _lastModified,
                VaryAcceptEncoding = true,
            };
        }

        // 압축 안 된 채로 저장된 것만 여기서 압축한다.
        // 이미 gzip 으로 저장된 것을 또 압축하면 브라우저가 한 겹만 풀어서 Cesium 이 깨진다.
        if (gzip && !storedGzip)
        {
            var compressed = TileFormat.Gzip(bytes);
            _gzipCache.Set(_id, key, compressed);
            return GzippedPayload(key, contentType, compressed, onRequest);
        }

        return new TilePayload
        {
            Bytes = bytes,
            ContentType = contentType,
            ContentEncoding = storedGzip ? "gzip" : null,
            ETag = MakeETag(key, bytes.Length),
            LastModified = _lastModified,
            VaryAcceptEncoding = onRequest,
        };
    }

    private TilePayload GzippedPayload(string key, string contentType, byte[] compressed, bool varyAcceptEncoding) => new()
    {
        Bytes = compressed,
        ContentType = contentType,
        ContentEncoding = "gzip",

        // 저장된 원본과는 다른 표현(content-coding)이라 ETag 도 달라야 한다.
        // 설정을 바꿔 압축을 껐다 켰을 때, 클라이언트가 들고 있던 다른 표현으로 304 를 받지 않게 한다.
        ETag = MakeETag(key, compressed.Length, "-gz"),
        LastModified = _lastModified,
        VaryAcceptEncoding = varyAcceptEncoding,
    };

    private bool ShouldGzip(string key, string contentType) => _gzipMode switch
    {
        GzipMode.Terrain => key.EndsWith(".terrain", StringComparison.OrdinalIgnoreCase),
        GzipMode.All => TileFormat.IsCompressible(contentType),
        _ => false,
    };

    /// <summary>
    /// 레이어를 콕 집어 정했으면(GzipLayers) 그대로, 다음으로 레이어가 들어있는 폴더(GzipFolders, 기본 3dtiles),
    /// 둘 다 아니면 terrain 만 GzipTerrain 을 따른다.
    /// jpg/png 는 이미 압축된 포맷이라 어느 쪽이든 압축하지 않는다(<see cref="TileFormat.IsCompressible"/>).
    /// </summary>
    private static GzipMode ResolveGzipMode(string name, TileServerOptions options)
    {
        if (options.GzipLayers.TryGetValue(name, out var enabled))
            return enabled ? GzipMode.All : GzipMode.None;

        // 파일과 같은 규칙이다. 3dtiles/ 밑에 3D Tiles 를 파일로 두든 RocksDB 로 두든 똑같이 나간다.
        if (options.ResolveGzipFolder(name) is { } folder)
            return folder ? GzipMode.All : GzipMode.None;

        return options.GzipTerrain ? GzipMode.Terrain : GzipMode.None;
    }

    private byte[]? ReadRaw(string key)
    {
        // 키는 대부분 짧다. 적당한 크기까지는 스택에서 UTF-8 로 바꿔 할당 없이 조회한다.
        if (Encoding.UTF8.GetMaxByteCount(key.Length) <= 512)
        {
            Span<byte> buffer = stackalloc byte[512];
            var written = Encoding.UTF8.GetBytes(key, buffer);
            var result = _db.Get(buffer[..written], null, _readOptions);
            return result is { Length: > 0 } ? result : null;
        }

        var value = _db.Get(Encoding.UTF8.GetBytes(key), null, _readOptions);
        return value is { Length: > 0 } ? value : null;
    }

    private static string? ReadContentsType(RocksDb db)
    {
        try
        {
            var value = db.Get(Encoding.UTF8.GetBytes(DbContentsType.HEAD_ContentsType));
            return value is { Length: > 0 } ? Encoding.UTF8.GetString(value) : null;
        }
        catch
        {
            // 있으면 좋은 정보일 뿐이다. 없거나 못 읽어도 서비스에는 아무 영향이 없다.
            return null;
        }
    }

    private static DateTimeOffset ReadFolderTimestamp(string path)
    {
        try
        {
            // CURRENT 는 DB 가 바뀔 때마다 갱신된다. 폴더 시각보다 내용 변경을 잘 반영한다.
            var current = System.IO.Path.Combine(path, "CURRENT");
            var utc = File.Exists(current)
                ? File.GetLastWriteTimeUtc(current)
                : Directory.GetLastWriteTimeUtc(path);

            // HTTP 날짜 헤더는 초 단위다. 밀리초를 잘라내지 않으면
            // If-Modified-Since 비교에서 항상 "더 최신" 으로 보여 304 가 안 나간다.
            return new DateTimeOffset(utc, TimeSpan.Zero).AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }

    private static string BuildETagSeed(string path, DateTimeOffset lastModified)
    {
        // HashCode 는 프로세스마다 시드가 달라서 재시작하면 ETag 가 바뀐다. 고정된 해시를 쓴다.
        // 경로는 대소문자를 무시한다(윈도우에서 같은 폴더를 다른 대소문자로 가리킬 수 있다).
        var hash = TileFormat.StableHash($"{path.ToUpperInvariant()}|{lastModified.UtcTicks}");
        return ((uint)(hash ^ (hash >> 32))).ToString("x8");
    }

    /// <summary>
    /// 강한 ETag.
    ///
    /// 내용 해시가 아니라 (DB 식별 씨앗 + 경로 해시 + 길이) 로 만든다.
    /// 조회 전용 핸들은 열린 시점의 스냅샷을 보므로, 이 값들이 같으면 내용도 같다.
    /// 응답마다 수십 KB 를 해시하지 않아도 되니 CPU 가 훨씬 덜 든다.
    ///
    /// variant 는 같은 키의 다른 표현을 가른다: "-gz"(응답할 때 압축), "-gunzip"(저장된 gzip 을 풀어서).
    /// </summary>
    private EntityTagHeaderValue MakeETag(string key, int length, string? variant = null)
    {
        var tag = string.Concat(
            "\"", _etagSeed, "-",
            TileFormat.StableHash(key).ToString("x16"), "-",
            length.ToString("x"), variant, "\"");

        return new EntityTagHeaderValue(tag);
    }

    public LayerDescription Describe(string state, string? error) => new()
    {
        Name = Name,
        Source = Source,
        Path = Path,
        State = state,
        Format = TileExtension,
        Gzip = _gzipMode == GzipMode.All || (_gzipMode == GzipMode.Terrain && TileExtension == "terrain"),
        GzipOnRequest = _gzipOnRequest,
        ContentsType = ContentsType,
        Error = error,
        NegativeCacheCount = _negative?.Count,
    };

    public void Dispose()
    {
        // 조회 전용 핸들은 flush 할 것이 없다. 그냥 닫는다.
        _db.Dispose();
    }
}
