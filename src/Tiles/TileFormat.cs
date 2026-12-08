using System.IO.Compression;

namespace Heliosen.TileFileServer.Tiles;

/// <summary>
/// 경로 → MIME, gzip 판별/압축.
///
/// DB 키는 저장소 루트 기준 상대경로라(DTB.RocksTileStore 의 키 규칙) 포맷은 확장자로만 판단한다.
/// 파일 폴더와 RocksDB 레이어가 같은 표를 쓴다.
/// </summary>
public static class TileFormat
{
    /// <summary>gzip 매직 넘버(1F 8B 08). 확실히 구분되므로 오탐 걱정은 없다.</summary>
    public static bool IsGzip(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 3 && bytes[0] == 0x1F && bytes[1] == 0x8B && bytes[2] == 0x08;

    /// <summary>
    /// gzip 으로 줄일 만한 내용인지. 이미지/영상/음성은 이미 압축된 포맷이라 아니다.
    /// gzip 으로 저장돼 있을 수 있는지 검사할 때도 같은 기준을 쓴다(jpg/png 는 gzip 으로 감싸 저장하지 않는다).
    /// </summary>
    public static bool IsCompressible(string contentType) =>
        !contentType.StartsWith("image/", StringComparison.Ordinal)
        && !contentType.StartsWith("video/", StringComparison.Ordinal)
        && !contentType.StartsWith("audio/", StringComparison.Ordinal);

    /// <summary>
    /// 압축 안 된 채로 저장된 타일을 응답용으로 gzip 한다.
    ///
    /// Optimal 기준 지형 타일 실측: 원본의 23~31%, 타일당 45~166us.
    /// SmallestSize 는 크기가 같고 두 배 느리다. Fastest 는 46% 로 덜 준다.
    /// </summary>
    public static byte[] Gzip(ReadOnlySpan<byte> raw)
    {
        using var output = new MemoryStream(raw.Length / 2 + 64);

        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(raw);

        return output.ToArray();
    }

    /// <summary>
    /// gzip 으로 저장된 내용을 푼다. gzip 제외 레이어에 gzip 을 받지 않는 클라이언트가 왔을 때만 쓴다.
    /// 깨진 gzip 이면 InvalidDataException 이 난다(그 요청만 500).
    /// </summary>
    public static byte[] Gunzip(byte[] compressed)
    {
        using var input = new MemoryStream(compressed, writable: false);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(compressed.Length * 3);

        gzip.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>
    /// 클라이언트가 gzip 을 받겠다고 했는지(Accept-Encoding).
    ///
    /// 헤더가 없으면 false 다. 규격상으로는 "아무거나 받는다" 로 읽을 수도 있지만,
    /// gzip 제외 레이어는 "요청할 때만 gzip" 이 목적이라 명시적으로 요청한 경우만 센다.
    /// gzip;q=0 은 거절이고, gzip 이 없어도 *;q>0 이면 받는 것으로 본다.
    /// 제외 레이어에서만 부르므로 다른 요청의 처리 경로에는 비용이 없다.
    /// </summary>
    public static bool AcceptsGzip(Microsoft.Extensions.Primitives.StringValues acceptEncoding)
    {
        if (Microsoft.Extensions.Primitives.StringValues.IsNullOrEmpty(acceptEncoding))
            return false;

        if (!Microsoft.Net.Http.Headers.StringWithQualityHeaderValue.TryParseList(acceptEncoding, out var codings))
            return false;

        double? gzip = null;
        double? any = null;

        foreach (var coding in codings)
        {
            var quality = coding.Quality ?? 1.0;

            if (coding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase)
                || coding.Value.Equals("x-gzip", StringComparison.OrdinalIgnoreCase))
                gzip = Math.Max(gzip ?? 0, quality);
            else if (coding.Value.Equals("*", StringComparison.Ordinal))
                any = quality;
        }

        return gzip is { } g ? g > 0 : any is > 0;
    }

    /// <summary>
    /// 프로세스가 바뀌어도 같은 값이 나오는 64비트 해시(FNV-1a).
    ///
    /// string.GetHashCode / HashCode 는 프로세스마다 시드가 달라서, ETag 에 쓰면 서버를 재시작할 때마다
    /// ETag 가 바뀌고 클라이언트 캐시가 전부 무효가 된다. 없는 타일 캐시의 키로도 쓴다.
    /// </summary>
    public static ulong StableHash(ReadOnlySpan<char> text)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    /// <summary>
    /// 확장자 → MIME 표.
    ///
    /// 파일 폴더는 일반 웹 서버처럼 동작해야 하므로(css, js, woff2, mp4 ...)
    /// 손으로 만든 표로는 부족하다. ASP.NET 의 정적 파일 MIME 표(약 380 종)를 그대로 쓰고,
    /// 그 표에 없는 타일 전용 확장자만 얹는다.
    /// css 를 octet-stream 으로 내보내면 브라우저가 스타일시트를 아예 적용하지 않는다.
    /// </summary>
    private static readonly Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider MimeProvider = CreateMimeProvider();

    private static Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider CreateMimeProvider()
    {
        var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();

        // 타일 쪽 확장자는 표준 표에 없다. 있는 것은 건드리지 않고 없는 것만 채운다.
        provider.Mappings[".terrain"] = "application/vnd.quantized-mesh";
        provider.Mappings[".pbf"] = "application/x-protobuf";
        provider.Mappings[".mvt"] = "application/x-protobuf";
        provider.Mappings[".b3dm"] = "application/octet-stream";
        provider.Mappings[".i3dm"] = "application/octet-stream";
        provider.Mappings[".pnts"] = "application/octet-stream";
        provider.Mappings[".cmpt"] = "application/octet-stream";
        provider.Mappings[".glb"] = "model/gltf-binary";
        provider.Mappings[".gltf"] = "model/gltf+json";
        provider.Mappings[".raw"] = "application/octet-stream";

        return provider;
    }

    /// <summary>
    /// 경로의 확장자로 MIME 을 정한다.
    /// RocksDB 레이어의 모든 키와 파일 폴더의 모든 파일이 이걸 쓴다.
    /// </summary>
    public static string ContentTypeForPath(string path) =>
        MimeProvider.TryGetContentType(path, out var contentType)
            ? contentType
            : "application/octet-stream";
}
