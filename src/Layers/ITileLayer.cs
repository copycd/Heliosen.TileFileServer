namespace Heliosen.TileFileServer.Layers;

/// <summary>
/// 하나의 레이어(= 루트 밑의 폴더 하나).
///
/// 구현은 모두 **스레드 안전하고 상태를 바꾸지 않는 조회 전용**이어야 한다.
/// 요청 스레드에서 그대로 호출된다.
/// </summary>
public interface ITileLayer : IDisposable
{
    string Name { get; }

    /// <summary>진단용 표기.</summary>
    string Source { get; }

    string Path { get; }

    /// <summary>
    /// 레이어 루트 기준 상대경로로 조회. 없으면 null.
    /// 타일(12/345/4455.jpg)이든 부가 파일(layer.json, tilemapresource.xml)이든 3D Tiles 조각이든 똑같다.
    ///
    /// acceptEncoding 은 요청의 Accept-Encoding 헤더 그대로다. gzip 제외 레이어만 들여다본다
    /// (파싱은 필요할 때만 하므로 다른 레이어에는 비용이 없다).
    /// </summary>
    TilePayload? Get(string relativePath, Microsoft.Extensions.Primitives.StringValues acceptEncoding);

    LayerDescription Describe(string state, string? error);
}
