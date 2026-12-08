using Heliosen.TileFileServer.Configuration;
using Heliosen.TileFileServer.Layers;

namespace Heliosen.TileFileServer.Endpoints;

/// <summary>
/// 타일 서비스 경로. 하나뿐이다.
///
///   /{layer}/{경로}   타일(12/345/4455.jpg), layer.json, tilemapresource.xml, tileset.json, 3D Tiles 조각 ...
///
/// URL 에서 레이어 이름(폴더 여러 단일 수 있다)을 떼면 나머지가 곧 DB 키다.
/// 좌표를 해석하지 않으므로 지도 유형마다 다른 경로 형식도 파일 폴더와 똑같이 서비스된다.
/// RocksDB 레이어가 아니면 루트 밑의 파일로 찾는다.
/// </summary>
internal static class TileEndpoints
{
    /// <summary>상태가 없는 결과라 요청마다 새로 만들 필요가 없다. 404 는 타일 서버에서 가장 흔한 응답이다.</summary>
    private static readonly IResult NotFound = Results.NotFound();

    private static readonly IResult ServiceUnavailable = Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    public static void Map(WebApplication app, TileServerOptions options, RootFileServer files)
    {
        // Cache-Control 값은 프로세스가 사는 동안 고정이다.
        // 요청마다 타입 헤더 객체를 만들어 문자열로 다시 조립하면 그게 그대로 낭비다.
        // 한 번 만들어 두고 헤더에 그 문자열만 꽂는다.
        var cacheControl = BuildCacheControl(options);

        // GET 과 HEAD 를 함께 받는다.
        // MapGet 만 쓰면 HEAD 요청이 405 로 떨어진다. nginx 는 HEAD 를 정상 처리하고,
        // 타일 존재 여부만 확인하려고 HEAD 를 쓰는 클라이언트가 실제로 있다.
        // (본문을 빼는 것은 ASP.NET 의 파일 결과 처리기가 알아서 한다.)
        string[] getAndHead = ["GET", "HEAD"];

        app.MapMethods("/{**path}", getAndHead, (
            string path,
            LayerCatalog catalog, HttpContext context) =>
                Serve(catalog, files, cacheControl, context, path));
    }

    private static string? BuildCacheControl(TileServerOptions options)
    {
        if (options.CacheMaxAgeSeconds <= 0)
            return null;

        return options.CacheImmutable
            ? $"public, max-age={options.CacheMaxAgeSeconds}, immutable"
            : $"public, max-age={options.CacheMaxAgeSeconds}";
    }

    private static IResult Serve(
        LayerCatalog catalog,
        RootFileServer files,
        string? cacheControl,
        HttpContext context,
        string path)
    {
        if (string.IsNullOrEmpty(path))
            return NotFound;

        // 상위 경로 이동은 무조건 거절한다.
        // (RocksDB 는 키 조회라 애초에 위험하지 않지만, 파일 레이어와 같은 규칙으로 두는 게 낫다.)
        if (path.Contains("..", StringComparison.Ordinal))
            return NotFound;

        // 레이어 이름이 몇 단인지 모르니 앞에서부터 맞춰본다.
        // 맞는 DB 가 없으면 파일로 찾는다.
        if (!catalog.TryResolveLayer(path, out var slot, out var relative))
            return ServeFromDisk(files, cacheControl, context);

        // 여기서 얻은 권한은 finally 에서 반드시 놓아야 한다.
        // 놓지 않으면 그 레이어의 DB 핸들이 영원히 닫히지 않는다.
        if (!slot.TryAcquire(out var layer, out var openError))
            return openError is null ? NotFound : ServiceUnavailable;

        try
        {
            var payload = layer.Get(relative, context.Request.Headers.AcceptEncoding);
            return payload is null ? NotFound : Write(context, cacheControl, payload);
        }
        catch (Exception ex)
        {
            // 이 요청 하나만 실패로 끝낸다. 예외를 밖으로 내보내면 요청은 어차피 500 이지만,
            // 여기서 잡으면 어느 레이어의 어느 경로였는지 로그에 남는다.
            LogReadFailure(context, ex, slot.Name, relative);
            return Results.StatusCode(StatusCodes.Status500InternalServerError);
        }
        finally
        {
            slot.Release();
        }
    }

    /// <summary>
    /// RocksDB 레이어가 아닌 요청을 루트 밑 파일로 찾는다.
    ///
    /// 라우트 값이 아니라 URL 경로를 그대로 쓴다.
    /// Request.Path 는 이미 퍼센트 디코딩된 값이라 그대로 파일 경로로 쓸 수 있다.
    /// </summary>
    private static IResult ServeFromDisk(RootFileServer files, string? cacheControl, HttpContext context)
    {
        var value = context.Request.Path.Value;

        // value 는 '/' 로 시작한다.
        if (string.IsNullOrEmpty(value) || value.Length < 2)
            return NotFound;

        var payload = files.TryGet(value[1..], context.Request.Headers.AcceptEncoding);
        return payload is null ? NotFound : Write(context, cacheControl, payload);
    }

    /// <summary>
    /// 응답을 만든다.
    ///
    /// 조건부 요청(If-None-Match / If-Modified-Since -> 304), Range(206), HEAD 처리는
    /// 직접 하지 않고 ASP.NET 의 파일 결과 처리기에 맡긴다. ETag 와 Last-Modified 만 넘겨주면
    /// 나머지는 이미 검증된 코드가 규격대로 해준다. 여기가 nginx 와 체감이 갈리는 지점이라
    /// 손으로 만들지 않는 게 맞다.
    /// </summary>
    private static IResult Write(HttpContext context, string? cacheControl, TilePayload payload)
    {
        if (cacheControl is not null)
            context.Response.Headers.CacheControl = cacheControl;

        if (payload.ContentEncoding is not null)
        {
            // 저장된 바이트가 이미 gzip 이다. 다시 압축하지 않고 그대로 내보내면서 헤더만 붙인다.
            context.Response.Headers.ContentEncoding = payload.ContentEncoding;
        }

        if (payload.VaryAcceptEncoding)
        {
            // gzip 제외 레이어는 Accept-Encoding 에 따라 gzip 본과 원본이 갈린다.
            // 이걸 안 붙이면 중간 캐시(CDN, 프록시)가 gzip 본을 gzip 을 못 받는 클라이언트에 내줄 수 있다.
            // 덮어쓰지 않고 덧붙인다. CORS 가 오리진을 지정하면 먼저 Vary: Origin 을 넣어 두기 때문이다.
            context.Response.Headers.Append(
                Microsoft.Net.Http.Headers.HeaderNames.Vary,
                Microsoft.Net.Http.Headers.HeaderNames.AcceptEncoding);
        }

        if (payload.PhysicalPath is not null)
        {
            // 경로만 넘기면 커널 sendfile 로 나간다.
            // ETag/Last-Modified 는 레이어가 파일 정보에서 만들어 넘겨준 값을 그대로 쓴다
            // (Results.File 이 알아서 채워주지 않는다).
            return Results.File(
                path: payload.PhysicalPath,
                contentType: payload.ContentType,
                fileDownloadName: null,
                lastModified: payload.LastModified,
                entityTag: payload.ETag,
                enableRangeProcessing: true);
        }

        return Results.Bytes(
            contents: payload.Bytes!,
            contentType: payload.ContentType,
            fileDownloadName: null,
            enableRangeProcessing: true,
            lastModified: payload.LastModified,
            entityTag: payload.ETag);
    }

    private static void LogReadFailure(HttpContext context, Exception ex, string layerName, string what)
    {
        var log = context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(typeof(TileEndpoints));

        log.LogError(ex, "조회에 실패했습니다. Layer={Layer} Target={Target}", layerName, what);
    }
}
