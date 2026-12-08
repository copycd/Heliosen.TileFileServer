namespace Heliosen.TileFileServer.Configuration;

/// <summary>appsettings.json 의 "TileServer" 섹션.</summary>
public sealed class TileServerOptions
{
    public const string SectionName = "TileServer";

    /// <summary>
    /// 레이어 폴더들이 들어있는 루트. 이 밑의 폴더 하나가 URL 첫 조각 하나가 된다.
    ///   {Root}/aaa  ->  /aaa/12/345/4455.jpg
    /// 상대경로면 실행 폴더 기준으로 절대화하고 %ENV% 도 풀어준다.
    /// </summary>
    public string Root { get; set; } = "tiles";

    /// <summary>
    /// 레이어 이름이 가질 수 있는 폴더 깊이. 1 이면 최상위 폴더만 레이어가 된다.
    ///
    ///   MaxLayerDepth = 1 :  {Root}/aaa            -> /aaa/12/345/4455.jpg
    ///   MaxLayerDepth = 2 :  {Root}/korea/seoul    -> /korea/seoul/12/345/4455.jpg
    ///
    /// **RocksDB 폴더에만 해당한다.** 파일은 목록에 담지 않으므로 깊이 제한이 없다
    /// (요청 때 URL 을 그대로 파일 경로로 쓴다).
    ///
    ///  - 폴더가 RocksDB 면 그게 레이어이고 거기서 끝이다. DB 안으로는 절대 들어가지 않는다.
    ///  - RocksDB 가 아니면 이 깊이까지 안으로 들어가 DB 를 찾는다. 그 폴더 자체는 레이어가 아니다.
    ///  - 이름이 숫자뿐인 폴더는 타일 레벨(z)로 보고 들어가지 않는다.
    ///    그게 없으면 파일 타일 폴더를 훑을 때마다 z/x 폴더 수만큼 디스크를 뒤진다.
    /// </summary>
    public int MaxLayerDepth { get; set; } = 3;

    /// <summary>
    /// 루트를 다시 훑어 **RocksDB 폴더 목록**을 갱신하는 주기(초). 0 이면 끈다.
    ///
    /// 파일은 목록에 담지 않으므로 이 훑기와 무관하다(요청 때 디스크에서 바로 찾는다).
    ///
    /// FileSystemWatcher 는 네트워크 드라이브 / 컨테이너 볼륨 / NFS 에서 이벤트를 놓치는 일이 흔하다.
    /// 그래서 감시는 "빠르게 반응하는 수단"으로만 쓰고, 실제로 믿는 건 이 주기적 재훑기다.
    /// </summary>
    public int RescanSeconds { get; set; } = 60;

    /// <summary>루트 폴더 감시로 변경을 즉시 감지할지. 실패해도 주기적 재훑기가 받쳐준다.</summary>
    public bool WatchFileSystem { get; set; } = true;

    /// <summary>
    /// 열려있는 모든 RocksDB 가 **함께 쓰는** 블록 캐시 크기(MB).
    ///
    /// 이걸 지정하지 않으면 RocksDB 는 DB 마다 자기 캐시를 따로 만든다.
    /// 레이어가 수십 개면 메모리가 그만큼 배로 늘어나서 상한이 없어진다.
    /// 하나를 공유하면 레이어 수와 무관하게 캐시 메모리 총량이 여기서 고정된다.
    /// </summary>
    public int BlockCacheMB { get; set; } = 512;

    /// <summary>
    /// DB 하나가 동시에 열어둘 SST 파일 수 상한. -1 은 무제한.
    ///
    /// 리눅스에서 레이어가 많으면 무제한이 파일 디스크립터를 바로 말려버린다
    /// (DB 하나가 수백 개를 열 수 있다). 상한을 두면 대신 열고 닫는 비용이 조금 붙는다.
    /// </summary>
    public int MaxOpenFilesPerDb { get; set; } = 256;

    /// <summary>
    /// "없는 타일" 을 기억해두는 레이어별 항목 수. 0 이면 끈다.
    ///
    /// 빌더가 기본 옵션으로 DB 를 만들기 때문에 SST 에 블룸 필터가 없다.
    /// 블룸 필터가 없으면 없는 키 조회를 미리 끊을 수 없어서 매번 인덱스를 뒤져야 한다.
    /// 지도 클라이언트는 자료 경계 밖 타일을 쉬지 않고 요청하므로 이 캐시가 실제로 잘 먹는다.
    /// </summary>
    public int NegativeCacheEntries { get; set; } = 100_000;

    /// <summary>Cache-Control 의 max-age(초). 0 이면 헤더를 안 붙인다.</summary>
    public int CacheMaxAgeSeconds { get; set; } = 3600;

    /// <summary>
    /// Cache-Control 에 immutable 을 붙인다.
    /// 타일 내용이 절대 안 바뀌는 배포라면 켜라. 클라이언트가 재검증조차 안 한다.
    /// </summary>
    public bool CacheImmutable { get; set; }

    /// <summary>
    /// 압축 안 된 채로 저장된 terrain 타일을 응답할 때 gzip 으로 보낸다.
    ///
    /// quantized-mesh 는 gzip 하면 원본의 1/3~1/4 로 준다. 기존 DB 를 다시 만들지 않고 응답만 줄이려는 것이다.
    /// Accept-Encoding 과 무관하게 항상 gzip 으로 보낸다(gzip 으로 저장된 DB 와 같은 동작. 브라우저는 알아서 푼다).
    /// DB 에 이미 gzip 으로 저장된 타일은 다시 압축하지 않고 그대로 나간다.
    /// 레이어를 <see cref="GzipLayers"/> 에 적었으면 그쪽이 우선이다.
    /// </summary>
    public bool GzipTerrain { get; set; } = true;

    /// <summary>
    /// 레이어별 gzip 응답 여부. 키는 URL 의 레이어 이름(korea/seoul 처럼), 값은 true/false.
    ///   true  -> jpg/png 가 아닌 타일을 gzip 으로 응답
    ///   false -> 압축하지 않음
    /// 적지 않은 레이어는 <see cref="GzipTerrain"/> 을 따른다.
    /// </summary>
    public Dictionary<string, bool> GzipLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 폴더별 gzip 응답 여부. 키는 루트 기준 폴더 경로(3dtiles, korea/3dtiles 처럼), 값은 true/false.
    ///   true  -> 그 폴더 밑의 jpg/png 가 아닌 것 전부(glb, b3dm, tileset.json ...)를 gzip 으로 응답
    ///   false -> 압축하지 않음
    ///
    /// **파일과 RocksDB 레이어에 똑같이 적용된다.** 기본값으로 3dtiles 폴더가 켜져 있어서,
    /// {Root}/3dtiles/ 밑에 3D Tiles 를 폴더째 넣으면 따로 설정하지 않아도 glb 가 gzip 으로 나간다.
    /// meshopt 로 압축한 glb 도 gzip 하면 더 준다(meshopt 는 엔트로피 코딩을 하지 않는다).
    ///
    /// 폴더가 겹치면 더 깊은 쪽이 이긴다("3dtiles": true, "3dtiles/raw": false).
    /// RocksDB 레이어는 <see cref="GzipLayers"/> 에 적었으면 그쪽이 우선이다.
    /// 기본값을 끄려면 "3dtiles": false 로 적는다(바인더가 기본 항목을 지우지 않고 덧쓰기 때문이다).
    /// </summary>
    public Dictionary<string, bool> GzipFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["3dtiles"] = true,
    };

    /// <summary>
    /// gzip 제외 레이어. 여기 적은 레이어(또는 폴더)는 gzip 을 강제하지 않고,
    /// **클라이언트가 Accept-Encoding: gzip 으로 요청할 때만** gzip 으로 보낸다.
    ///
    /// 다른 레이어는 Accept-Encoding 과 무관하게 항상 gzip 이다(<see cref="GzipTerrain"/> 등).
    /// gzip 을 풀지 못하는 클라이언트가 붙는 레이어를 여기 적는다.
    ///
    /// 무엇을 압축할지는 그대로 <see cref="GzipLayers"/> / <see cref="GzipFolders"/> / <see cref="GzipTerrain"/> 이 정하고,
    /// 이 목록은 "언제 보낼지" 만 바꾼다. 클라이언트가 gzip 을 요청하지 않으면
    /// DB 나 파일에 gzip 으로 저장된 것도 풀어서 보낸다. 응답에는 Vary: Accept-Encoding 이 붙는다.
    ///
    /// 항목은 RocksDB 레이어 이름 또는 루트 기준 폴더 경로다. 폴더를 적으면 그 밑이 전부 해당한다
    /// ("3dtiles/building" -> 그 폴더의 파일과 그 이름의 DB, "3dtiles" -> 3dtiles 밑 전부).
    /// </summary>
    public string[] GzipExcludeLayers { get; set; } = [];

    /// <summary>
    /// 응답할 때 압축한 타일을 들고 있을 메모리 상한(MB). 0 이면 캐시 없이 매번 압축한다.
    /// 한 번 압축한 타일은 여기서 꺼내 쓰므로 DB 조회와 압축을 둘 다 건너뛴다.
    /// </summary>
    public int GzipCacheMB { get; set; } = 256;

    /// <summary>RocksDB 체크섬 검증. 끄면 조금 빨라지지만 손상된 블록을 그대로 내보낼 수 있다.</summary>
    public bool VerifyChecksums { get; set; } = true;

    /// <summary>레이어 열기에 실패했을 때 다시 시도하기까지 기다리는 초. 매 요청마다 재시도하는 걸 막는다.</summary>
    public int OpenRetrySeconds { get; set; } = 30;

    /// <summary>기동할 때 모든 레이어를 미리 열어본다. 문제를 첫 요청이 아니라 로그에서 먼저 보게 된다.</summary>
    public bool WarmupOnStart { get; set; } = true;

    /// <summary>
    /// 레이어에서 내려간 DB 핸들을 실제로 닫기 전에 기다리는 초.
    ///
    /// 진행 중인 요청은 참조 카운트로 이미 보호되지만, 폴더가 잠깐 사라졌다 돌아오는
    /// (rsync, 재배포) 경우에 핸들을 곧바로 버리지 않도록 하는 여유분이다.
    /// </summary>
    public int RetireGraceSeconds { get; set; } = 10;

    /// <summary>이름이 여기 있으면 레이어로 만들지 않는다.</summary>
    public string[] IgnoreFolders { get; set; } = [];

    /// <summary>CORS 허용. 웹 지도 클라이언트가 다른 오리진에서 붙으려면 필요하다.</summary>
    public bool EnableCors { get; set; } = true;

    /// <summary>비우면 모든 오리진 허용(자격증명 없음). 채우면 그 오리진만 허용한다.</summary>
    public string[] AllowedOrigins { get; set; } = [];

    /// <summary>/admin/* 사용 여부.</summary>
    public bool EnableAdmin { get; set; } = true;

    /// <summary>
    /// 채우면 /admin/* 이 X-Admin-Token 헤더를 요구한다.
    /// 비워두면 루프백에서 온 요청만 받는다(외부에 그냥 열지 않기 위한 기본값).
    /// </summary>
    public string? AdminToken { get; set; }

    /// <summary>실행 폴더 기준으로 Root 를 절대경로로 만든다.</summary>
    public string ResolveRoot(string contentRootPath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(
            string.IsNullOrWhiteSpace(Root) ? "tiles" : Root);

        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(contentRootPath, expanded));
    }

    /// <summary>말이 안 되는 값을 안전한 값으로 끌어올린다. 설정 오타로 서버가 죽지 않게.</summary>
    public void Normalize()
    {
        // 라우팅에서 깊이마다 경로를 등록하므로 상한을 둔다.
        MaxLayerDepth = Math.Clamp(MaxLayerDepth, 1, 4);

        if (BlockCacheMB < 8) BlockCacheMB = 8;
        if (MaxOpenFilesPerDb == 0 || MaxOpenFilesPerDb < -1) MaxOpenFilesPerDb = 256;
        if (NegativeCacheEntries < 0) NegativeCacheEntries = 0;
        if (CacheMaxAgeSeconds < 0) CacheMaxAgeSeconds = 0;
        if (OpenRetrySeconds < 1) OpenRetrySeconds = 1;
        if (RescanSeconds < 0) RescanSeconds = 0;
        if (RetireGraceSeconds < 0) RetireGraceSeconds = 0;
        if (GzipCacheMB < 0) GzipCacheMB = 0;
        IgnoreFolders ??= [];
        AllowedOrigins ??= [];

        // 레이어 이름은 카탈로그와 같은 규칙(대소문자 무시, '/' 구분)으로 맞춘다.
        // 바인더가 사전을 새로 만들면 비교자가 기본값(대소문자 구분)으로 돌아가므로 여기서 다시 만든다.
        // "korea\seoul", "/korea/seoul/" 처럼 적어도 같은 레이어로 잡히게 한다.
        var gzipLayers = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, enabled) in GzipLayers ?? new Dictionary<string, bool>())
            gzipLayers[name.Replace('\\', '/').Trim('/')] = enabled;
        GzipLayers = gzipLayers;

        // 폴더 규칙도 같은 방식으로 맞춘다. 빈 이름은 "루트 전체" 가 되어 버리므로 버린다.
        var gzipFolders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, enabled) in GzipFolders ?? new Dictionary<string, bool>())
        {
            var folder = name.Replace('\\', '/').Trim('/');
            if (folder.Length > 0)
                gzipFolders[folder] = enabled;
        }
        GzipFolders = gzipFolders;

        GzipExcludeLayers = (GzipExcludeLayers ?? [])
            .Select(static name => name?.Replace('\\', '/').Trim('/') ?? "")
            .Where(static name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// 경로(파일 경로 또는 레이어 이름)가 <see cref="GzipExcludeLayers"/> 에 걸리는지.
    /// 걸리면 gzip 을 강제하지 않고 클라이언트가 요청할 때만 보낸다.
    /// </summary>
    public bool IsGzipExcluded(ReadOnlySpan<char> path)
    {
        foreach (var folder in GzipExcludeLayers)
        {
            if (IsUnderFolder(path, folder))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 경로(파일 경로 또는 레이어 이름)가 <see cref="GzipFolders"/> 의 어느 폴더 밑에 있으면 그 값, 아니면 null.
    ///
    /// 파일 요청마다 불린다. 항목이 몇 개 안 되므로 전부 보면서 가장 깊은(긴) 폴더를 고른다.
    /// 문자열을 새로 만들지 않는다.
    /// </summary>
    public bool? ResolveGzipFolder(ReadOnlySpan<char> path)
    {
        bool? result = null;
        var longest = 0;

        foreach (var (folder, enabled) in GzipFolders)
        {
            if (folder.Length <= longest || !IsUnderFolder(path, folder))
                continue;

            result = enabled;
            longest = folder.Length;
        }

        return result;
    }

    /// <summary>path 가 folder 자체이거나 그 밑이면 true. "3dtiles" 는 "3dtiles2/..." 에 걸리지 않는다.</summary>
    private static bool IsUnderFolder(ReadOnlySpan<char> path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && (path.Length == folder.Length || path[folder.Length] == '/');
}
