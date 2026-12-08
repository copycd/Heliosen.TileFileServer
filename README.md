# Heliosen TileFileServer

`DTB.RocksTileStore` 로 만든 타일 DB 를 **nginx 처럼** HTTP 로 내보내는 서버.
Windows / Linux 양쪽에서 같은 코드로 돈다.

루트 폴더 밑에 DB 폴더를 넣으면 **폴더 이름이 그대로 URL 첫 조각**이 된다. 설정에 레이어를 적을 필요가 없다.

```
/srv/tiles/               <- TileServer.Root
├── aaa/                  RocksDB (jpg 래스터)   ->  /aaa/12/345/4455.jpg
├── bbb/                  RocksDB (terrain)      ->  /bbb/4/222/5555.terrain
├── ccc/                  그냥 파일               ->  /ccc/7/12/99.png
└── korea/                (묶음 폴더, 레이어 아님)
    ├── seoul/            RocksDB                ->  /korea/seoul/12/345/4455.jpg
    └── busan/            RocksDB                ->  /korea/busan/4/222/5555.terrain
```

**레이어 목록에 담는 것은 RocksDB 뿐이다.** 파일은 목록 없이 URL 그대로 내보낸다(일반 웹 서버처럼).
자세한 규칙은 [폴더 여러 단으로 묶기](#폴더-여러-단으로-묶기) 참고.

---

## 빠르게 띄우기

```bash
dotnet run --project src
```

타일 루트를 지정해서:

```bash
TileServer__Root=/srv/tiles dotnet run --project src
```

기본 포트는 `7080`. 브라우저로 `http://localhost:7080/` 을 열면 현재 서비스 중인 레이어 목록이 나온다.

표본 DB 로 시험해보려면:

```bash
dotnet run --project tools/SampleStore -- ./tiles
```

`tiles/aaa`(jpg)와 `tiles/bbb`(gzip terrain)를 만든다. 빌더와 **같은 키 포맷 + 같은 기본 옵션**으로 만들기 때문에, 이걸로 되면 실제 DB 로도 된다.

---

## URL 규칙

| 요청 | 동작 |
|---|---|
| `/{layer}/{경로}` | RocksDB 레이어. **경로가 곧 DB 키다**: `12/345/4455.jpg`, `layer.json`, `tilemapresource.xml`, `0/0/0.b3dm` ... |
| `/{경로}` | RocksDB 레이어에 걸리지 않으면 루트 밑 파일 |
| `/` | 서버 상태 + 레이어 목록 (HTML) |
| `/status` | 서버 상태 (JSON) |
| `/healthz` | 헬스체크 |
| `/version` | 버전 |

**DB 키 = 레이어 루트 기준 상대경로.** 타일과 부가 파일을 구분하지 않는다(`DTB.RocksTileStore` 의 키 규칙).
빌더가 파일로 출력할 때의 경로를 그대로 키로 쓰므로, 같은 내용을 파일로 풀어 둔 폴더와 URL 이 똑같다.

서버는 **좌표를 해석하지 않는다.** URL 에서 레이어 이름을 떼고 나머지로 한 번 조회할 뿐이다.

- 지도 유형마다 다른 경로 형식(`z/x/y`, `z/y/x` ...)도 파일 폴더와 똑같이 그대로 서비스된다.
- 좌표 범위 검사나, 레벨을 1바이트에 넣다가 `z=256` 이 `z=0` 으로 감싸도는 문제가 애초에 없다.
- **확장자를 추측하지 않는다.** jpg 로 만든 DB 에 `.png` 로 요청하면 404 다. 확장자 없는 `/{layer}/{z}/{x}/{y}` 도 404.
  (예전의 `ExtensionFallback` 과 "대표 포맷으로 내보내기" 는 없앴다.)
- `012/345/4455.jpg` 와 `12/345/4455.jpg` 는 다른 키다. 파일 폴더와 같은 동작이다.

레이어 이름은 URL 앞에서부터 맞춘다(`korea/seoul/12/...` → 레이어 `korea/seoul`).
RocksDB 폴더 안으로는 들어가지 않으므로 레이어가 레이어를 품을 수 없고, 처음 맞는 접두사가 유일한 답이다.
대부분인 한 단 레이어는 사전 조회 한 번에 끝나고, 접두사 문자열도 새로 만들지 않는다.

### 예전 형식 DB 는 서비스하지 않는다

타일을 `[kind][level][col][row]` 10바이트 바이너리 키로 넣던 예전 DB 는 **열 때 거부한다.**
그 레이어만 실패 상태가 되고(`/admin/layers` 의 `state=failed`, 이유는 `error`) 요청은 503 이다.
로그에는 `예전 형식(타일 키 10바이트) RocksDB 입니다. 경로 키 형식으로 다시 만들거나 변환해야 합니다.` 가 남는다.
경로로 찾다가 조용히 전부 404 가 나면 원인을 찾기 어려워서, 열 때 끊는다.

판별은 열 때 Seek 한 번이다. 경로 키는 제어 문자로 시작할 수 없으므로(키 규칙이 막는다),
첫 바이트가 제어 문자인 키가 있으면 예전 형식이다. 메타 키 없이 처음부터 경로 키로 만든 DB(3D Tiles 등)는 그대로 열린다.

### 파일 폴더는 일반 웹 서버다

RocksDB 레이어에 걸리지 않은 요청은 전부 파일로 찾는다. **타일 규칙이 없다.** URL 경로가 곧 파일 경로다.
목록에 담지 않으므로 폴더를 미리 훑지도 않는다.

```
{Root}/site/css/style.css       ->  /site/css/style.css
{Root}/site/img/sub/photo.jpg   ->  /site/img/sub/photo.jpg
{Root}/site/99/1/2.png          ->  /site/99/1/2.png     (z 상한 같은 건 없다)
```

- **URL 을 그대로 파일 경로로 쓴다.** 라우트에서 파싱한 숫자로 경로를 다시 조립하지 않는다.
  그러면 `07` 이 `7` 로 정규화되어 실제로 있는 `07/12/99.png` 를 못 찾는다.
  앞자리 0, 공백(`%20`), 한글, `+` 가 들어간 이름 모두 그대로 찾는다.
- **좌표 범위 제한 없음.** 애초에 파일 폴더에는 좌표라는 개념이 없다. 그냥 경로다.
- **확장자를 추측하지 않는다.** 없는 파일에 대해 `.jpg`, `.png` 를 뒤지지 않고 그대로 404 다.
  확장자 없는 파일이 실제로 있으면 그건 그대로 내보낸다.
- **MIME 은 ASP.NET 정적 파일 표(약 380 종)를 쓴다.** css, js, woff2, svg, mp4, wasm 다 제대로 나간다.
  거기에 타일 전용 확장자(`.terrain`, `.pbf`, `.b3dm`, `.glb` ...)만 얹었다.
- ETag / 304 / Range / HEAD 는 RocksDB 레이어와 똑같이 동작한다.
- **예외: `3dtiles` 폴더 밑은 gzip 으로 나간다.** `GzipFolders` 로 정한다. [3D Tiles 폴더는 응답할 때 gzip 한다](#3d-tiles-폴더는-응답할-때-gzip-한다) 참고.

**RocksDB 내부 파일은 내보내지 않는다.** 등록된 DB 폴더는 카탈로그가 먼저 가져가지만,
복사가 덜 끝났거나 `MaxLayerDepth` 보다 깊어서 등록되지 않은 DB 가 남을 수 있다.
그 SST 를 그대로 내려받게 두면 DB 전체를 복원할 수 있으므로,
`CURRENT` / `LOCK` / `IDENTITY` / `LOG*` / `MANIFEST-*` / `OPTIONS-*` / `*.sst` / `*.blob` 은 404 로 막는다.

디렉터리 색인(`/site/` -> `index.html`)은 하지 않는다. 필요하면 넣을 수 있다.

**레이어 이름은 대소문자를 구분하지 않는다.** Linux 에서 폴더가 `ccc` 여도 `/CCC/...` 로 받는다.
(nginx on Linux 와 다른 점이다. 플랫폼 간 동작을 같게 맞추려고 일부러 이렇게 했다.)

---

## 폴더 여러 단으로 묶기

레이어가 많아지면 최상위에 다 늘어놓기보다 지역·제품별로 묶는 게 낫다.
`MaxLayerDepth`(기본 3) 까지 폴더를 겹쳐도 되고, **폴더 경로가 그대로 URL 이 된다.**

```
{Root}/korea/seoul/          ->  /korea/seoul/12/345/4455.jpg
{Root}/asia/japan/tokyo/     ->  /asia/japan/tokyo/12/345/4455.jpg
{Root}/korea/seoul/layer.json ->  /korea/seoul/layer.json
```

### 무엇이 레이어가 되는가

**레이어 목록에는 RocksDB 만 담는다.** 파일은 담지 않는다.

폴더를 볼 때 판단은 두 줄이면 끝난다.

1. **폴더가 RocksDB 면 그게 레이어다.** 거기서 끝이고 안으로는 절대 들어가지 않는다.
   DB 안에 무엇이 있어도(파일이든 또 다른 DB 든) 서비스되지 않는다.
2. **RocksDB 가 아니면 `MaxLayerDepth` 까지 안으로 들어가 DB 를 찾는다.**
   그 폴더 자체는 레이어가 아니라 이름만 빌려주는 묶음 폴더다.

파일은 이 판단에 끼지 않는다. 요청이 오면 URL 을 그대로 `{Root}` 밑 파일 경로로 쓴다.
그래서 파일 폴더를 미리 훑을 이유가 없다 — 목록도, 깊이 제한도, 가지 규칙도 필요 없다.

```
{Root}/dem/korea/      RocksDB  ->  /dem/korea/{z}/{x}/{y}.{ext}     목록에 있음
{Root}/raster/korea/   RocksDB  ->  /raster/korea/{z}/{x}/{y}.{ext}  목록에 있음
{Root}/test/           RocksDB  ->  /test/{z}/{x}/{y}.{ext}          목록에 있음
{Root}/test_file/...   파일      ->  /test_file/...                   목록에 없음, 그냥 나감
```

메인 페이지와 `/admin/layers` 에는 앞의 셋만 나온다. 파일은 목록이 없으니 나올 것도 없다.

### 폴더 이름을 숫자만으로 짓지 말 것

**이름이 숫자뿐인 폴더는 안으로 들어가지 않는다.** 타일 레벨(z)로 보기 때문이다.

이게 없으면 DB 를 찾는다고 파일 타일 트리를 파고들어, z/x 폴더 수만큼(레벨 14 면 수만 개)
매 훑기마다 디스크를 뒤진다. z/x/y 는 전부 숫자이고 사람이 짓는 묶음 이름(`korea`, `dem`)은
그렇지 않으니, 이 한 줄짜리 검사로 "여기부터는 타일 트리다" 를 공짜로 구분한다.

그래서 `{Root}/2024/seoul/` 처럼 **숫자만으로 된 묶음 폴더는 인식되지 않는다.**
`y2024` 처럼 글자를 하나 섞으면 된다.

### 목록을 얼마나 자주 훑나

| 계기 | 시점 |
|---|---|
| 주기적 훑기 | `RescanSeconds` 마다 (기본 **60 초**) |
| 폴더 감시 | 루트·묶음 폴더에 변화가 오면 1 초 디바운스 후 |
| `/admin/reload` | 즉시 |
| 떼어내기(detach) 만료 | 즉시 |

배경 작업이 1 초마다 조건만 확인한다(디스크는 안 본다).

훑는 비용은 파일을 목록에 담지 않게 되면서 사실상 사라졌다.
루트 밑에 z/x 폴더 3,085 개짜리 파일 타일 트리를 두고 재봐도 **재훑기 한 번이 2.4 ms** 다
(기준선 `/healthz` 는 0.17 ms). 파일 트리 안으로 들어가지 않기 때문이다.

### 훑기가 서비스에 부하가 되나

**안 된다.** 조회 경로는 재훑기 락을 잡지 않는다.
레이어 사전은 `FrozenDictionary` 스냅샷이라 읽는 쪽은 `Volatile.Read` 한 번이고,
갱신은 새 사전을 만들어 참조만 바꿔 끼운다. 둘이 서로 기다릴 일이 없다.

기본값의 **30 배로 조여서**(2 초마다) 부하를 걸고 재봤다. 순서 효과를 상쇄하려고 ABBA 로 교차 측정했다.

| 순서 | 설정 | RPS | p99 |
|---|---|---|---|
| 1 | 훑기 OFF | 215,881 | 0.46 ms |
| 2 | 2 초마다 훑기 | 159,280 | 0.72 ms |
| 3 | 2 초마다 훑기 | 163,028 | 0.59 ms |
| 4 | 훑기 OFF | **161,441** | 0.65 ms |
| 5 | 훑기 OFF | **161,758** | 0.68 ms |

4·5 번(훑기 OFF)이 2·3 번(2 초 훑기)과 같다. 1 번만 높은 것은 첫 실행 이상치다.
즉 **훑기를 켜고 끄는 차이가 측정되지 않는다.** 기본값 60 초라면 더 말할 것도 없다.

### 새 DB 는 배경에서 미리 연다

훑기 자체보다 신경 쓸 것은 **DB 를 여는 비용**이다.
MANIFEST 를 읽고 SST 를 여는 데 DB 가 크면 수십~수백 ms 가 든다.
이걸 첫 요청 스레드에서 하면 그 요청 하나가 그만큼 멈춘다.

그래서 훑기가 새 DB 를 찾으면 **락을 놓은 뒤 배경 작업 스레드에서 미리 열어둔다.**
요청은 항상 이미 열린 핸들을 받는다.

```
새 DB 투입 -> 목록에 뜬 시점의 상태: "open"   (첫 요청 전에 이미 열려 있다)
첫 요청: 3.3 ms  (열기 비용이 아니라 그 연결의 첫 요청 비용)
```

락 안에서 열면 그동안 `detach`/`attach`/`reload` 가 전부 막히므로 반드시 락 밖에서 연다.

### 서버 상태 보기

첫 화면(`/`)에 상태표가 있고, 같은 내용을 `/status` 로 JSON 으로도 받는다.

```
가동 시간       3일 4시간 12분
시작 시각       2026-09-02 09:56:56 +09:00
현재 시각       2026-09-02 13:09:03 +09:00
버전            1.2608.26
타일 루트       /srv/tiles
RocksDB 레이어  4
목록 훑기       09:56:57 · 60초마다 (다음 56초 뒤) · 폴더 감시 켜짐
블록 캐시       0 / 512 MB 사용
gzip 캐시       0 / 256 MB 사용 · 2개 · 적중 7 / 미스 3
메모리          관리 힙 7 MB · 작업 집합 93 MB
런타임          .NET 10.0.11 · Microsoft Windows 10.0.26200
호스트          COPYCD-HELDESK · 코어 28
```

값은 요청이 올 때 그 자리에서 읽는다. **요청마다 갱신하는 카운터는 두지 않았다.**
"총 요청 수" 같은 것을 넣으려면 공유 카운터를 매 요청 올려야 하는데,
초당 수십만 요청 구간에서는 그 카운터가 코어 사이에서 캐시 라인을 튕겨 실제로 처리량을 깎는다.
상태 화면 하나 때문에 낼 비용이 아니라서 뺐다. 필요하면 넣을 수 있다.

gzip 캐시의 적중/미스 수는 예외다. `MemoryCache` 가 스레드마다 따로(`ThreadLocal`) 세기 때문에
코어 사이에서 캐시 라인을 튕기지 않는다. 미스에는 DB 에 이미 gzip 으로 저장돼서 캐시에 넣지 않는 타일의 조회도 들어간다.

> `/` 와 `/status` 는 인증이 없다. 타일 루트의 절대경로와 메모리·가동시간이 보인다.
> 사내망이면 문제없지만 외부에 열려 있다면 앞단에서 막거나 `/admin` 처럼 토큰을 걸어야 한다.

### 그래도 자동 훑기를 끄고 싶다면

명령을 내릴 때만 목록을 갱신하게 할 수 있다. 설정 두 줄이면 된다.

```json
"TileServer": {
  "RescanSeconds": 0,        // 주기적 훑기 끔
  "WatchFileSystem": false   // 폴더 감시 끔
}
```

이러면 **`/admin/reload` 를 부를 때만** 목록이 갱신된다. 확인한 동작:

```
DB 를 넣고 8 초 대기       -> 404   (자동으로 잡지 않는다)
POST /admin/reload         -> {"reloaded":true,"count":4}
같은 요청 다시             -> 200
```

`/admin/*` 은 토큰을 설정하지 않았으면 루프백에서만 받는다.
운영 서버에서 원격으로 부르려면 `AdminToken` 을 설정하고 헤더를 실어 보낸다.

```bash
curl -X POST http://127.0.0.1:7080/admin/reload
curl -X POST -H "X-Admin-Token: <토큰>" https://tiles.example.com/admin/reload
```

배포 스크립트 마지막 줄에 넣어두면 "DB 복사 -> reload" 가 한 번에 끝난다.
다만 위 실측대로 훑기는 부하가 아니므로, 기본값(60 초)을 그대로 두는 쪽을 권한다.
자동 훑기를 끄면 DB 를 넣고 reload 를 깜빡했을 때 조용히 404 가 난다.

### 성능은 떨어지지 않는다

같은 내용의 DB 를 깊이만 바꿔 두고 재봤다 (동시성 64, 8 초, 교차 측정).

| 라운드 | 깊이 1 | 깊이 2 | 깊이 3 |
|---|---|---|---|
| 1 | 218,565 | 171,143 | 172,263 |
| 2 | 168,078 | 168,451 | 174,872 |
| 3 | 172,399 | 170,724 | 166,125 |

오차 범위 안에서 같다 (라운드 1 의 깊이 1 은 첫 실행 이상치다).

이유는 조회 경로가 깊이와 무관하기 때문이다. 레이어를 찾는 것은 `FrozenDictionary` 조회 **한 번**이고,
사전의 키가 `"aaa"` 든 `"korea/seoul"` 든 비용이 같다. 깊이마다 라우트를 미리 등록해 두므로
경로 해석도 ASP.NET 의 라우팅 트리가 처리한다.

깊이 2 이상에서만 레이어 이름 문자열을 하나 만든다(요청당 수십 바이트).
깊이 1 은 경로 조각을 그대로 쓰므로 예전과 완전히 같다.

> `MaxLayerDepth: 1` 로 두면 최상위 폴더만 DB 로 인식한다. 상한은 4 다.

---

## nginx 에서 넘어올 때 알아둘 것

정적 파일 서버로서 기대하는 동작은 다 들어있다. 직접 만들지 않고 ASP.NET 의 파일 결과 처리기에 넘겼다.

- `ETag` + `If-None-Match` → **304**
- `Last-Modified` + `If-Modified-Since` → **304**
- `Range` → **206**
- `HEAD`
- `Cache-Control: public, max-age=…` (`CacheImmutable` 로 `immutable` 추가)
- CORS (기본 모든 오리진 GET/HEAD 허용)

ETag 는 응답마다 내용을 해시하지 않는다.
조회 전용 RocksDB 핸들은 **열린 시점의 스냅샷**을 보므로 핸들이 사는 동안 내용이 불변이다.
그래서 `(DB 지문 + 경로 해시 + 길이)` 만으로 강한 ETag 를 만들 수 있고, CPU 를 거의 쓰지 않는다.
DB 를 갈아끼우면 지문이 바뀌어 ETag 도 바뀐다 → 클라이언트 캐시가 자동으로 무효화된다.

해시는 고정 함수(FNV-1a)를 쓴다. 예전에는 프로세스마다 시드가 바뀌는 `HashCode` 를 써서
**서버를 재시작할 때마다 같은 타일의 ETag 가 바뀌었다**(실측: 같은 DB·같은 타일이 `eaad9230-…` → `bb0caf15-…`).
지금은 재시작해도 같은 값이라, 재시작 전에 받은 ETag 로도 304 가 나간다.

### gzip 으로 저장된 terrain

빌더(`DrvHeightTerrain.writeGZipped`)는 terrain 타일을 gzip 으로 넣는 경우가 있다.
그때 `Content-Encoding: gzip` 을 붙이지 않으면 Cesium 이 압축된 바이트를 그대로 파싱하다 깨진다.
그래서 **매직 넘버(1F 8B 08)로 판별해서** 헤더를 붙인다. jpg/png 는 애초에 검사하지 않는다.

저장된 바이트가 gzip 이면 `Accept-Encoding` 과 무관하게 gzip 으로 보낸다
(압축 안 된 원본이 없으므로. nginx `gzip_static always` 와 같은 동작이다).
단 [gzip 제외 레이어](#gzip-제외-레이어-클라이언트가-요청할-때만-gzip)는 클라이언트가 요청하지 않으면 풀어서 보낸다.

### 압축 안 된 terrain 은 응답할 때 gzip 한다

DB 를 다시 만들지 않고 응답만 줄이려는 것이다. quantized-mesh 는 gzip 하면 많이 준다.

| 표본 지형 DB | 원본 대비 | 압축 시간(타일당) |
|---|---|---|
| 타일 2179장, 평균 3.3 KB | 30.8% | 45 µs |
| 그중 8 KB 이상 380장, 평균 15 KB | 28.4% | 166 µs |

- 기본으로 **terrain 만** 켜져 있다(`GzipTerrain`). 레이어별로 `GzipLayers` 에서 켜고 끈다.
  `true` 로 지정한 레이어는 이미지가 아닌 것 전부(타일, `layer.json`, 3D Tiles 조각 ...)를 압축한다.
- 위 gzip 저장 DB 와 똑같이 **`Accept-Encoding` 과 무관하게 항상 gzip** 으로 보낸다(gzip 제외 레이어만 예외).
- DB 에 이미 gzip 으로 저장된 타일은 다시 압축하지 않는다(두 번 압축하면 Cesium 이 깨진다).
- jpg/png 는 이미 압축된 포맷이라 설정과 무관하게 압축하지 않는다.
- 한 번 압축한 타일은 **gzip 캐시**(`GzipCacheMB`, 모든 레이어 공유)에서 꺼내 쓴다. DB 조회와 압축을 둘 다 건너뛴다.
  캐시 키가 레이어 이름이 아니라 레이어 인스턴스라서, DB 를 갈아끼우면(핸들을 다시 열면) 옛 DB 로 압축한 타일은 다시 나가지 않는다.
- ETag 는 원본과 구분된다(끝에 `-gz`). 설정을 바꿔 압축을 껐다 켜도 다른 표현으로 304 가 나가지 않는다.

```jsonc
"GzipTerrain": true,
"GzipLayers": { "bbb": false, "korea/busan": true },   // 키는 URL 의 레이어 이름
"GzipCacheMB": 256
```

실측(Windows 11, Release, .NET HttpClient 동시성 64, 로컬 루프백, 같은 terrain 타일을 5초씩 두 번):
원본 231,304 / 169,698 RPS, gzip 캐시 적중 223,330 / 224,593 RPS.
측정 오차 범위 안에서 같고, 응답 크기는 7,686 B → 2,242 B.

첫 화면 레이어 목록에서 이 설정이 켜진 레이어는 끝에 `, gzip` 이 붙는다.
`/admin/layers` 에는 레이어마다 `gzip` 으로 나온다.

### 3D Tiles 폴더는 응답할 때 gzip 한다

루트 밑 `3dtiles` 폴더에 3D Tiles 를 데이터별 폴더로 넣으면, 설정 없이 glb 가 gzip 으로 나간다.

```
{Root}/3dtiles/
├── building/            파일   ->  /3dtiles/building/tileset.json, /3dtiles/building/LOD-0/a.glb   (gzip)
└── city/                RocksDB ->  /3dtiles/city/tileset.json ...                                 (gzip)
```

- **파일과 RocksDB 레이어에 똑같이 적용된다.** 데이터를 파일로 풀어 두든 DB 로 넣든 응답이 같다.
- jpg/png 가 아닌 것 전부(glb, b3dm, i3dm, pnts, gltf, bin, tileset.json ...)를 압축한다. 이미지는 압축하지 않는다.
- meshopt(`EXT_meshopt_compression`)로 압축한 glb 도 gzip 하면 더 준다.
  meshopt 는 엔트로피 코딩을 하지 않고, 범용 압축기가 한 번 더 줄이기 좋은 형태로 내놓는 코덱이다.
- 나머지 규칙은 RocksDB 응답 압축과 같다. `Accept-Encoding` 과 무관하게 항상 gzip(gzip 제외 레이어만 예외),
  이미 gzip 으로 저장된 파일(확장자는 `.glb` 그대로)은 다시 압축하지 않음, ETag 끝에 `-gz`.
- 파일은 한 번 압축한 것을 **gzip 캐시**(`GzipCacheMB`)에 둔다. 키에 (경로, 수정 시각, 길이)를 넣으므로
  파일을 덮어쓰면 옛 압축본은 다시 나가지 않는다.
- 64 MB 를 넘는 파일은 압축하지 않고 그대로(sendfile) 내보낸다. 압축하려면 파일 전체를 메모리로 읽어야 해서다.

폴더 이름과 켜고 끄기는 `GzipFolders` 로 바꾼다. 키는 루트 기준 폴더 경로이고, 겹치면 더 깊은 쪽이 이긴다.

```jsonc
"GzipFolders": {
  "3dtiles": true,          // 기본값. 끄려면 false 로 적는다(지우기만 하면 기본값이 남는다)
  "3dtiles/raw": false,     // 그 밑의 일부만 끄기
  "korea/3dtiles": true     // 다른 곳에 둔 3D Tiles 폴더
}
```

RocksDB 레이어는 우선순위가 `GzipLayers`(레이어 이름) → `GzipFolders`(폴더) → `GzipTerrain` 이다.

실측(Windows 11, Release, 로컬 루프백, Obj2Tiles 가 만든 6.2 MB glb, 텍스처가 67% 를 차지):
첫 요청 105 ms(읽기 + 압축), 이후 캐시 적중 3~5 ms. 응답 크기는 6,238,688 B → 5,340,512 B.
이 glb 는 meshopt/양자화를 하지 않고 PNG 텍스처를 품고 있어서 덜 준다. 텍스처 비중이 작을수록 많이 준다.

### gzip 제외 레이어: 클라이언트가 요청할 때만 gzip

위의 응답 압축(`GzipTerrain` / `GzipLayers` / `GzipFolders`)과 gzip 으로 저장된 타일은 **`Accept-Encoding` 과 무관하게 항상 gzip** 이다.
브라우저는 늘 `Accept-Encoding: gzip` 을 보내므로 문제가 없지만, gzip 을 풀지 못하는 클라이언트가 붙는 레이어가 있으면
`GzipExcludeLayers` 에 적는다. 그 레이어는 **클라이언트가 gzip 을 요청할 때만** gzip 으로 나간다.

```jsonc
"GzipExcludeLayers": [ "3dtiles/building", "bbb" ]
```

| 클라이언트 `Accept-Encoding` | 압축 대상(glb, json, terrain ...) | gzip 으로 저장된 것 | jpg/png |
|---|---|---|---|
| `gzip` 포함 (브라우저) | gzip | 저장된 그대로 gzip | 원본 |
| 없음 / `identity` / `gzip;q=0` | **원본** | **풀어서 원본** | 원본 |

- 항목은 RocksDB 레이어 이름 또는 루트 기준 폴더 경로다. 폴더를 적으면 그 밑이 전부 해당한다
  (`"3dtiles"` → 3dtiles 밑의 파일과 DB 전부, `"3dtiles/building"` → 그 데이터 하나).
- **무엇을** 압축할지는 그대로 `GzipLayers` / `GzipFolders` / `GzipTerrain` 이 정한다. 이 목록은 **언제** 보낼지만 바꾼다.
  그래서 jpg 레이어를 적어도 달라지는 것이 없고, 압축을 꺼 둔 레이어(`GzipLayers` 가 `false`)는 요청해도 압축하지 않는다.
- `Accept-Encoding` 헤더가 없으면 gzip 을 보내지 않는다. 명시적으로 요청한 경우만 센다(`gzip`, `x-gzip`, `*` 이고 `q` 가 0 이 아닐 때).
- 이 레이어의 응답에는 `Vary: Accept-Encoding` 이 붙는다. 중간 캐시(CDN, 프록시)가 gzip 본을 gzip 을 못 받는 클라이언트에 내주지 않게 하려는 것이다.
- 저장된 gzip 을 풀어서 보낸 응답은 ETag 끝에 `-gunzip` 이 붙는다(gzip 본, 원본과 구분).
- 파일은 원본을 보낼 때도 sendfile 그대로다. 미리 gzip 해 둔 파일인지 보려고 앞 3바이트만 읽는다.
- 앞단에 nginx 를 둔다면 `Accept-Encoding` 을 지우지 말고 넘겨야 한다([앞단에 nginx 를 두는 경우](#앞단에-nginx-를-두는-경우)).

첫 화면 레이어 목록에서는 `, gzip(요청 시)` 로, `/admin/layers` 에는 `gzipOnRequest` 로 나온다.

### 요청 로그

`appsettings.json` 에서 `Microsoft.AspNetCore` 를 `Warning` 으로 낮춰뒀다.
`Information` 으로 두면 요청마다 로그가 몇 줄씩 찍혀서 **그 로깅이 가장 큰 병목이 된다**.
nginx 의 `access_log off` 에 해당한다. 요청 단위 추적이 필요하면 그때만 올린다.

---

## 설정

`appsettings.json` 의 `TileServer` 섹션. 전부 환경변수로도 덮어쓸 수 있다 (`TileServer__Root=...`).

| 키 | 기본값 | 설명 |
|---|---|---|
| `Root` | `tiles` | 레이어 폴더들이 있는 루트 |
| `MaxLayerDepth` | `3` | RocksDB 를 찾아 들어갈 깊이(1~4). 파일과 무관 |
| `RescanSeconds` | `60` | **RocksDB 목록** 재훑기 주기. `0` 이면 끔 |
| `WatchFileSystem` | `true` | 폴더 감시로 즉시 반응 |
| `BlockCacheMB` | `512` | **모든 DB 가 공유하는** 블록 캐시 |
| `MaxOpenFilesPerDb` | `256` | DB 하나가 열어둘 SST 수. `-1` 무제한 |
| `NegativeCacheEntries` | `100000` | "없는 타일" 기억 개수. `0` 이면 끔 |
| `CacheMaxAgeSeconds` | `3600` | `Cache-Control: max-age` |
| `CacheImmutable` | `false` | `immutable` 추가 |
| `GzipTerrain` | `true` | 압축 안 된 terrain 을 gzip 으로 응답 |
| `GzipLayers` | `{}` | 레이어별 gzip 응답 `true`/`false`. 적지 않은 레이어는 `GzipFolders`, 그다음 `GzipTerrain` 을 따름 |
| `GzipFolders` | `{"3dtiles": true}` | 폴더별 gzip 응답 `true`/`false`. 그 폴더 밑의 파일과 RocksDB 레이어 모두 |
| `GzipExcludeLayers` | `[]` | gzip 제외 레이어(이름 또는 폴더). 클라이언트가 `Accept-Encoding: gzip` 으로 요청할 때만 gzip |
| `GzipCacheMB` | `256` | 응답할 때 압축한 타일 캐시(모든 레이어 공유). `0` 이면 매번 압축 |
| `VerifyChecksums` | `true` | RocksDB 체크섬 검증 |
| `OpenRetrySeconds` | `30` | 열기 실패 후 재시도 간격 |
| `WarmupOnStart` | `true` | 기동 때 전부 열어봄 |
| `RetireGraceSeconds` | `10` | 사라진 레이어를 닫기까지의 여유 |
| `IgnoreFolders` | `[]` | 레이어로 만들지 않을 폴더 이름 |
| `EnableCors` / `AllowedOrigins` | `true` / `[]` | 비우면 모든 오리진 |
| `EnableAdmin` / `AdminToken` | `true` / `null` | 아래 참고 |

포트는 `Kestrel` 섹션에서:

```bash
Kestrel__Endpoints__Http__Url=http://0.0.0.0:7080
```

> 포트는 `appsettings.json` **한 곳에서만** 정한다.
> `launchSettings.json` 에 `applicationUrl` 을 적으면 `ASPNETCORE_URLS` 가 설정되고,
> Kestrel 은 두 소스가 겹치는 것만 보고 (값이 같아도) 이런 경고를 낸다:
> `Overriding address(es) ... Binding to endpoints defined via IConfiguration instead.`
> 그래서 `launchSettings.json` 에는 일부러 `applicationUrl` 을 두지 않았다.
>
> `launchSettings.json` 은 `appsettings.json` 과 달리 **JSON 주석을 지원하지 않는다.**
> 주석을 넣으면 파싱이 조용히 실패해서 프로필이 통째로 무시되고
> (`ASPNETCORE_ENVIRONMENT=Development` 도 안 먹어서 Production 으로 뜬다).

---

## 메모리와 파일 디스크립터 (중요)

### 블록 캐시는 반드시 공유해야 한다

빌더는 DB 를 **기본 옵션**으로 만든다. 우리가 캐시를 지정하지 않으면 RocksDB 는
**DB 마다 자기 블록 캐시를 따로** 만든다. 레이어가 30 개면 캐시도 30 개가 되어 메모리 상한이 사라진다.
이 서버는 LRU 캐시 하나를 만들어 모든 DB 에 물려주므로, 레이어 수와 무관하게
캐시 메모리 총량이 `BlockCacheMB` 에서 고정된다. 인덱스/필터 블록도 같은 캐시에 넣어 함께 상한을 받게 했다.

대략적인 메모리: `BlockCacheMB` + `GzipCacheMB` + 레이어당 수 MB + .NET 런타임.

### 파일 디스크립터 (Linux)

RocksDB 는 DB 하나가 SST 파일을 수백 개 열어둔다.

```
레이어 수 × MaxOpenFilesPerDb + 여유분  <  ulimit -n
```

기본 `ulimit -n` 이 1024 인 환경에서는 **레이어 서너 개가 한계**다.
(실측: 레이어 2 개에 216 개 fd 사용.)
`deploy/heliosen-tileserver.service` 는 `LimitNOFILE=65535` 로 잡아뒀다.
기동할 때 한도가 빠듯하면 서버가 직접 경고 로그를 남긴다.

### 없는 타일 캐시

빌더가 기본 옵션으로 DB 를 만들기 때문에 SST 에 **블룸 필터가 없다.**
블룸 필터가 있으면 없는 키를 인덱스도 안 보고 끊을 수 있는데, 없으면 매번 레벨별 인덱스를 뒤져야 한다.
즉 **miss 가 hit 보다 비싸다.** 그런데 지도 클라이언트는 자료 경계 밖 타일을 화면 이동마다 계속 요청한다.
그래서 레이어마다 "없는 타일" 을 기억하는 캐시를 둔다(항목당 8 바이트, 락/할당 없음).

> 빌더 쪽에서 DB 를 만들 때 블룸 필터를 켜면(`BlockBasedTableOptions.SetFilterPolicy`)
> miss 성능이 근본적으로 좋아진다. 이 서버는 없어도 동작하도록 만들어져 있다.

---

## DB 를 바꿔 넣기

### 레이어 추가 / 삭제

폴더를 넣거나 빼면 된다. 감시 + 주기적 재훑기가 잡는다 (실측 1~3 초).

복사가 진행 중인 폴더는 등록하지 않는다. `CURRENT` 가 없는데 `MANIFEST-*` / `*.sst` 가 보이면
"아직 준비 안 된 DB" 로 보고 건너뛰므로, 복사 중에 반쪽짜리로 서비스되는 일이 없다.

### 같은 이름으로 내용만 교체

조회 전용 핸들은 스냅샷을 본다. 그래서 폴더 내용이 바뀌면 **다시 열어야** 한다.
`CURRENT` 의 시각·크기와 `MANIFEST` 이름을 지문으로 삼아 변화를 감지하고 자동으로 다시 연다.

**Linux** — 그냥 바꿔치기하면 된다. 열린 핸들이 있어도 폴더를 지울 수 있고(unlink 의미),
지문이 바뀌면 자동으로 다시 연다. (실측 1 초)

```bash
rm -rf /srv/tiles/aaa && cp -r /staging/aaa /srv/tiles/aaa
```

**Windows** — 열려있는 RocksDB 가 SST 파일을 잠그므로 폴더를 지우거나 이름을 바꿀 수 **없다**.
핸들을 먼저 놓게 해야 한다.

```bash
curl -X POST "http://localhost:7080/admin/detach/aaa?seconds=60"
# 이제 폴더를 교체한다
curl -X POST "http://localhost:7080/admin/attach/aaa"
```

`detach` 는 핸들을 놓고 지정한 시간 동안 그 이름을 다시 등록하지 않는다.
`attach` 를 안 불러도 시간이 지나면 자동으로 돌아온다.

진행 중인 요청은 참조 카운트가 지켜준다. 마지막 요청이 끝난 뒤에 핸들이 닫히므로
부하 중에 떼어내도 안전하다 (아래 검증 참고).

---

## 관리 엔드포인트

`AdminToken` 을 설정하면 `X-Admin-Token` 헤더를 요구한다.
설정하지 않으면 **루프백에서 온 요청만** 받는다(설정 없이 외부에 열리지 않게 하려고).

| 엔드포인트 | 설명 |
|---|---|
| `GET /admin/layers` | 레이어 상태, 포맷, 캐시 사용량 |
| `POST /admin/reload` | 지금 바로 재훑기 |
| `POST /admin/reopen` | 모든 DB 핸들을 강제로 다시 열기 |
| `POST /admin/detach/{layer}?seconds=60` | 핸들을 놓고 잠시 등록 중지 |
| `POST /admin/attach/{layer}` | 떼어낸 레이어 즉시 복귀 |

전부 끄려면 `EnableAdmin: false`.

---

## 배포

빌드하는 OS 와 배포 대상 OS 는 **달라도 된다.** `dotnet publish -r <RID>` 는 크로스 컴파일이라
윈도우에서 리눅스용을, 리눅스에서 윈도우용을 만들 수 있다. 네이티브 RocksDB 도 RID 에 맞는 것이
NuGet 패키지에서 골라져 들어간다.

| 만드는 곳 | 명령 | 결과 |
|---|---|---|
| Windows | `.\publish.ps1` | `publish\win-x64` |
| Windows | `.\publish.ps1 -Rid linux-x64` | `publish\linux-x64` |
| Linux | `./publish-linux.sh` | `publish/linux-x64` |

`publish-linux.sh` 는 bash 스크립트라 PowerShell 에서는 실행되지 않는다.
윈도우에서 리눅스용을 만들려면 `publish.ps1 -Rid linux-x64` 를 쓴다(WSL 도 필요 없다).

### Linux

```bash
./publish-linux.sh
sudo cp -r publish/linux-x64 /opt/heliosen-tileserver
sudo cp deploy/heliosen-tileserver.service /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl enable --now heliosen-tileserver
journalctl -u heliosen-tileserver -f
```

유닛 파일은 조회 전용 서버에 맞춰 강화해뒀다(`ProtectSystem=strict`, 타일 폴더는 `ReadOnlyPaths`).

> **윈도우에서 만들어 옮겼다면 실행 권한을 다시 줘야 한다.**
> NTFS 에는 실행 비트가 없어서 zip / scp 로 옮기면 `-rw-r--r--` 로 떨어지고
> `./Heliosen.TileFileServer` 가 `Permission denied` 로 죽는다.
>
> ```bash
> chmod +x Heliosen.TileFileServer
> ```
>
> chmod 를 못 하는 상황이면 dll 을 직접 실행해도 된다(실행 비트가 필요 없다).
> systemd 유닛의 `ExecStart` 도 이렇게 쓸 수 있다.
>
> ```bash
> dotnet ./Heliosen.TileFileServer.dll
> ```
>
> 리눅스에서 `./publish-linux.sh` 로 직접 만들면 이 문제가 없다(`chmod +x` 까지 해준다).

### Windows

```powershell
.\publish.ps1
```

> `publish.ps1` 은 **UTF-8 BOM 으로 저장해야 한다.**
> Windows PowerShell 5.1 은 BOM 이 없으면 스크립트를 시스템 코드페이지(한국어 Windows = 949)로
> 읽어서 한글 메시지가 `?꾨즺` 처럼 깨진다. PowerShell 7 은 BOM 없이도 UTF-8 로 읽는다.
> 편집기에서 다시 저장할 때 BOM 이 빠지지 않게 주의할 것.
>
> 반대로 `publish-linux.sh` 에는 **BOM 을 넣으면 안 된다.**
> `#!/usr/bin/env bash` 앞에 BOM 이 붙으면 shebang 을 인식하지 못해 실행 자체가 실패한다.

프레임워크 의존이 기본이라 대상 서버에 .NET 10 런타임이 필요하다.
런타임을 깔 수 없으면 `-SelfContained` 를 준다.

배포본에 들어가는 어셈블리 (Windows/Linux 동일):

```
Heliosen.TileFileServer.dll   서버
DTB.RocksTileStore.dll        타일 키 / 포맷 정의 (빌더와 공유)
CCd.IOs.dll, CCd.Core.dll     DTB.RocksTileStore 의 의존성
Polly.dll, Polly.Core.dll     CCd.Core 의 의존성
RocksDbSharp.dll              RocksDB 관리형 바인딩
rocksdb.dll / librocksdb.so   RocksDB 네이티브 (약 12 MB)
```

`DTB.RocksTileStore` 는 `lib/net10.0` 에 IL 어셈블리 하나로 들어있어서(RID 중립)
Windows 와 Linux 에서 같은 파일이 쓰인다. 난독화된 Release 빌드도 리눅스에서 확인했다.

서비스로 돌리려면 **NSSM** 을 권한다. 이 서버는 콘솔 앱이라 Windows 서비스 제어 신호를 직접 처리하지 않는다.

```powershell
nssm install HeliosenTileServer C:\heliosen-tileserver\Heliosen.TileFileServer.exe
nssm set HeliosenTileServer AppEnvironmentExtra TileServer__Root=D:\tiles
nssm start HeliosenTileServer
```

정식 Windows 서비스 지원이 필요하면 `Microsoft.Extensions.Hosting.WindowsServices` 패키지를 추가하고
`Program.cs` 에 `builder.Host.UseWindowsService();` 한 줄을 넣으면 된다.
(패키지를 받을 수 없는 환경도 있어서 기본 의존성에서는 빼뒀다.)

### 앞단에 nginx 를 두는 경우

굳이 필요하진 않지만, TLS 종료나 기존 구성 유지를 위해 앞에 둘 수 있다.

```nginx
location / {
    proxy_pass http://127.0.0.1:7080;
    proxy_http_version 1.1;
    proxy_set_header Host $host;

    # 이 서버가 이미 Content-Encoding 을 정확히 붙인다. 손대지 않는다.
    # Accept-Encoding 은 지우지 말고 그대로 넘긴다(proxy_set_header Accept-Encoding "" 금지).
    # gzip 제외 레이어(GzipExcludeLayers)는 클라이언트의 Accept-Encoding 을 보고 gzip 여부를 정한다.
}
```

> 예전 예시에는 `proxy_set_header Accept-Encoding "";` 가 있었다.
> 다른 레이어는 Accept-Encoding 을 보지 않아서 상관없지만, 이 줄이 있으면 **gzip 제외 레이어는 절대 gzip 으로 나가지 않는다.**
> 이 서버가 `Content-Encoding` 을 붙인 응답은 nginx 가 다시 압축하지 않으므로 그냥 넘기면 된다.

---

## 실측 (검증 결과)

Windows 11, Release 빌드, 동시성 64, 로컬 루프백.

| 시나리오 | RPS | p50 | p99 | 실패 |
|---|---|---|---|---|
| hit (있는 타일) | 224,974 | 0.17 ms | 0.78 ms | 0 |
| miss (전부 없는 타일) | 168,847 | 0.23 ms | 1.76 ms | 0 |
| mixed (70% hit) | 172,549 | 0.24 ms | 1.27 ms | 0 |
| **chaos** (부하 중 detach/attach 34 회) | 233,463 | 0.20 ms | 0.93 ms | **0** |

위 표는 바이너리 타일 키 시절의 측정이다. 경로 키로 바꾼 뒤 같은 데이터(한반도 L0~L14 53만 장, 값은 실제 타일)를
바꾸기 전 서버와 번갈아 6번씩 잰 비율(바꾼 뒤/바꾸기 전, 중앙값)은 이렇다. 두 서버의 응답은 바이트까지 같았다.

| 시나리오 | 바꾸기 전 | 바꾼 뒤 | 비율 |
|---|---|---|---|
| 영상 jpg 있는 타일 | 138,717 | 135,577 | 1.00 |
| 지형 terrain (gzip 캐시 적중) | 222,399 | 222,545 | 1.02 |
| 없는 타일 | 240,542 | 237,928 | 1.01 |

(.NET HttpClient 동시성 64, 로컬 루프백. 이 PC 는 실행마다 처리량이 크게 흔들려서 한 번씩 재면 의미가 없고,
 붙여 잰 쌍의 비율로 봐야 한다.)

chaos 는 20 초 동안 468 만 요청을 넣으면서 레이어를 계속 떼었다 붙인 것이다.
참조 카운트가 깨지면 해제된 메모리를 만져서 프로세스가 그대로 죽는데(관리 예외가 아니라 try/catch 로도 못 막는다),
프로세스는 같은 PID 로 살아있었고 오류 로그도 0 줄이었다.

Linux(WSL2 Ubuntu, .NET 10)에서도 같은 바이너리로 전부 확인했다:
타일/부가파일 서비스, gzip 헤더, 304(양쪽 레이어), HEAD, 경로 탈출 차단,
핫 리로드 1 초, **detach 없이 제자리 DB 교체 1 초**, 오류 0 건.

---

## 설계 메모

**참조 카운트로 핸들 수명 관리** — 요청이 RocksDB 를 읽는 중에 `Dispose` 하면 네이티브 크래시다.
카탈로그가 몫 하나를 들고, 요청이 잠깐 하나를 더 든다. 0 이 될 때만 닫는다.
빠른 경로는 `Interlocked` 두 번뿐이라 락 경합이 없다.

**조회 경로에 락이 없다** — 레이어 사전은 `FrozenDictionary` 로 만들어 두고,
갱신할 때 새 사전을 참조 하나만 바꿔 끼운다. 읽는 쪽은 항상 일관된 스냅샷을 본다.

**요청당 할당 최소화** — 키(UTF-8)는 512 바이트까지 `stackalloc`, 레이어 이름은 문자열을 새로 만들지 않고 span 으로 찾는다.
`Cache-Control` 문자열은 기동 때 한 번 만들어 재사용, 404 결과 객체도 재사용한다.
조회는 URL 경로 그대로 **항상 한 번**만 한다.

**레이어 하나가 깨져도 나머지는 돈다** — 열기는 첫 요청까지 미루고,
실패하면 그 레이어만 실패로 두고 백오프한다. 재훑기는 어떤 예외도 밖으로 내보내지 않는다.

**루트가 사라져도 버틴다** — 네트워크 마운트가 끊겨서 루트가 안 보일 때
레이어를 전부 내려버리면 마운트가 돌아올 때까지 서비스가 완전히 죽는다.
그래서 경고만 남기고 기존 핸들을 유지한다.

**감시는 보조 수단** — `FileSystemWatcher` 는 네트워크 드라이브·컨테이너 볼륨에서 이벤트를 놓친다.
버퍼가 넘치면 통째로 잃는다. 그래서 실제로 믿는 건 주기적 재훑기이고, 감시는 반응을 빠르게 하는 용도다.

감시 범위는 **루트 + 묶음 폴더를 각각 비재귀로** 잡는다. 셋 중 하나를 골라야 했다.

- 재귀 감시(`IncludeSubdirectories=true`)는 DB 하나 복사에 SST 파일 수천 개 이벤트가 쏟아져
  버퍼를 넘기고, 넘치는 순간 이벤트를 통째로 잃는다.
- 루트만 감시하면 중첩 레이어(`korea/seoul`)의 추가·삭제를 놓친다.
  `korea` 안의 변화는 루트의 변화가 아니라서 주기적 재훑기(기본 30 초)까지 기다려야 한다.
- 묶음 폴더는 안에 DB 파일이 없고 폴더만 있다. 비재귀로 감시하면 폴더 생성/삭제/이름변경만
  몇 건 들어오므로 넘칠 일이 없다. 새 묶음 폴더가 생기면 재훑기가 감시 대상에 추가한다.

주기적 재훑기를 **완전히 끈 상태**(`RescanSeconds: 0`)로 확인했다.
중첩 폴더 안의 레이어 삭제·복귀, 새 묶음 폴더째 추가, 그 안의 레이어 추가 모두 2 초에 잡힌다.
감시 폴더 수는 64 개로 제한한다(핸들 보호).

**키 규칙은 DTB.RocksTileStore 것을 쓰고, DB 여는 것은 직접 한다** — 이 분담에는 이유가 있다.

키 쪽(경로 정규화 `NormalizeKey`, 예전 형식 판별 `ThrowIfLegacyBinaryKeyDb`, 타일 확장자 확인 `DetectTileExtension`,
`IsRocksDBDirectory`, `DbContentsType`)은 빌더와 어긋나면 DB 를 아예 못 읽는 부분이라 반드시 한 곳에만 있어야 한다.
그래서 전부 위임했다.

반면 DB 를 여는 것은 `RocksTileStore` 를 쓰지 않고 `RocksDb.OpenReadOnly` 를 직접 호출한다.
`RocksTileStore` 의 생성자가 `DbOptions` 를 내부에서 만들고 밖으로 열어주지 않기 때문에,
그걸 쓰면 아래 세 가지를 지정할 방법이 없어진다.

- **공유 블록 캐시** — 없으면 DB 마다 자기 캐시가 생겨서 메모리 상한이 사라진다
- **`MaxOpenFiles`** — 없으면(기본 무제한) 리눅스에서 파일 디스크립터가 마른다
- **`cache_index_and_filter_blocks`** — 없으면 인덱스/필터 블록이 캐시 밖에서 무제한으로 쌓인다

레이어를 수십 개 얹는 서버에서는 이 셋이 OOM 과 "Too many open files" 를 가르는 부분이라
포기할 수 없었다. (`RocksTileStore` 에 옵션을 받는 생성자가 생기면 이쪽도 위임할 수 있다.)

---

## 구조

```
src/
├── Program.cs                     기동, Kestrel/CORS 설정
├── Configuration/
│   ├── TileServerOptions.cs       설정
│   └── ResourceLimits.cs          fd 한도 확인/경고
├── Tiles/
│   └── TileFormat.cs              MIME / gzip 판별·압축 / 고정 해시 (키 규칙은 DTB.RocksTileStore 위임)
├── Layers/
│   ├── ITileLayer.cs              레이어 인터페이스
│   ├── RocksDbTileLayer.cs        RocksDB 조회 (경로 = 키)
│   ├── RootFileServer.cs          루트 밑 파일(일반 웹 서버, GzipFolders 밑은 gzip)
│   ├── LayerSlot.cs               참조 카운트 + 지연 열기 + 백오프
│   ├── LayerCatalog.cs            탐색, 핫 리로드, 은퇴
│   ├── LayerProbe.cs              폴더 판정 + 지문
│   ├── RocksDbEnvironment.cs      공유 블록 캐시 / DB 옵션
│   ├── GzipTileCache.cs           응답할 때 압축한 타일 캐시
│   └── NegativeTileCache.cs       없는 타일 캐시
└── Endpoints/
    ├── TileEndpoints.cs           타일 경로
    └── AdminEndpoints.cs          상태/관리 경로

tools/SampleStore/                 시험용 표본 DB 생성기
deploy/                            systemd 유닛
```
