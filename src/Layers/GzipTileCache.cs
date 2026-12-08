using System.Diagnostics.CodeAnalysis;
using Heliosen.TileFileServer.Configuration;
using Microsoft.Extensions.Caching.Memory;

namespace Heliosen.TileFileServer.Layers;

/// <summary>
/// 응답할 때 gzip 으로 압축한 타일을 들고 있는다. 싱글턴으로 하나만 산다.
///
/// 압축 자체는 싸지만(타일당 0.05~0.17ms), 같은 타일을 요청마다 다시 압축할 이유는 없다.
/// 여기서 꺼내 쓰면 압축뿐 아니라 DB 조회까지 건너뛴다.
///
/// 키에 레이어 이름이 아니라 **레이어 인스턴스 번호**를 쓴다.
/// DB 를 갈아끼우면 카탈로그가 핸들을 다시 열면서 레이어 인스턴스가 새로 생기므로,
/// 옛 DB 로 압축해둔 타일은 다시는 조회되지 않는다(쓰이지 않다가 만료되거나 상한에 밀려 나간다).
/// 조회 전용 핸들은 열린 시점의 스냅샷만 보므로 인스턴스가 같으면 내용도 같다. ETag 와 같은 근거다.
///
/// 블록 캐시와 마찬가지로 레이어 수와 무관하게 총량이 <see cref="TileServerOptions.GzipCacheMB"/> 에서 고정된다.
///
/// <see cref="TileServerOptions.GzipFolders"/> 로 압축하는 루트 밑 파일도 같은 캐시를 쓴다(키 모양이 달라 섞이지 않는다).
/// </summary>
internal sealed class GzipTileCache : IDisposable
{
    /// <summary>항목 하나당 키/메타데이터 몫(추정). 상한을 바이트로 셀 때 같이 넣는다.</summary>
    private const int EntryOverhead = 128;

    /// <summary>
    /// 이 시간 동안 안 쓰인 타일은 내보낸다.
    /// 내용이 바뀌어서가 아니라(바뀌지 않는다) 안 쓰는 메모리를 돌려주려는 것이다.
    /// </summary>
    private static readonly TimeSpan SlidingExpiration = TimeSpan.FromMinutes(10);

    private readonly MemoryCache? _cache;

    public GzipTileCache(TileServerOptions options)
    {
        LimitMB = options.GzipCacheMB;

        if (LimitMB > 0)
        {
            _cache = new MemoryCache(new MemoryCacheOptions
            {
                SizeLimit = (long)LimitMB * 1024 * 1024,

                // 상태 화면의 사용량/적중 수에 쓴다.
                // 카운터가 스레드마다 따로(ThreadLocal) 있어서 코어 사이에서 캐시 라인을 튕기지 않는다.
                TrackStatistics = true,
            });
        }
    }

    /// <summary>설정한 상한(MB). 0 이면 캐시를 쓰지 않는다.</summary>
    public int LimitMB { get; }

    /// <summary>(레이어 인스턴스 번호, DB 키).</summary>
    private readonly record struct Key(long Layer, string Path);

    /// <summary>
    /// (전체 경로, 수정 시각, 길이). 루트 밑 파일용.
    ///
    /// 파일은 RocksDB 스냅샷과 달리 제자리에서 바뀔 수 있다. 수정 시각과 길이를 키에 넣어서
    /// 파일을 덮어쓰면 옛 압축본이 다시 조회되지 않게 한다(정적 파일 ETag 와 같은 근거).
    /// </summary>
    private readonly record struct FileKey(string Path, long LastWriteTicks, long Length);

    public bool TryGet(long layer, string key, [NotNullWhen(true)] out byte[]? compressed) =>
        TryGetCore(new Key(layer, key), out compressed);

    public void Set(long layer, string key, byte[] compressed) =>
        SetCore(new Key(layer, key), compressed);

    public bool TryGetFile(string fullPath, long lastWriteTicks, long length, [NotNullWhen(true)] out byte[]? compressed) =>
        TryGetCore(new FileKey(fullPath, lastWriteTicks, length), out compressed);

    public void SetFile(string fullPath, long lastWriteTicks, long length, byte[] compressed) =>
        SetCore(new FileKey(fullPath, lastWriteTicks, length), compressed);

    private bool TryGetCore(object key, [NotNullWhen(true)] out byte[]? compressed)
    {
        compressed = null;

        return _cache is not null
            && _cache.TryGetValue(key, out compressed)
            && compressed is not null;
    }

    private void SetCore(object key, byte[] compressed)
    {
        _cache?.Set(key, compressed, new MemoryCacheEntryOptions
        {
            Size = compressed.Length + EntryOverhead,
            SlidingExpiration = SlidingExpiration,
        });
    }

    /// <summary>진단용. 캐시를 끈 상태면 null.</summary>
    public MemoryCacheStatistics? GetStatistics() => _cache?.GetCurrentStatistics();

    public void Dispose() => _cache?.Dispose();
}
