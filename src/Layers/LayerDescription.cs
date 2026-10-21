namespace Heliosen.TileFileServer.Layers;

/// <summary>/admin/layers 응답용. 진단이 목적이다.</summary>
public sealed class LayerDescription
{
    public required string Name { get; init; }
    public required string Source { get; init; }
    public required string Path { get; init; }
    public required string State { get; init; }

    /// <summary>첫 타일의 확장자(jpg, terrain ...). 레벨 폴더가 없는 DB(3D Tiles 등)는 null.</summary>
    public string? Format { get; init; }

    /// <summary>
    /// 이 레이어의 타일을 응답할 때 gzip 으로 압축하는지. (GzipTerrain / GzipLayers 설정)
    /// DB 에 이미 gzip 으로 저장된 타일은 이 값과 무관하게 저장된 그대로 gzip 으로 나간다.
    /// </summary>
    public bool Gzip { get; init; }

    public string? ContentsType { get; init; }
    public string? Error { get; init; }
    public long? NegativeCacheCount { get; init; }
}
