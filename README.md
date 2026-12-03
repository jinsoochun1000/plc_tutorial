# PLC Monitoring Tutorial — 개발자 가이드

![PLC Monitoring Tutorial 메인 화면 (Virtual Simulator 연결 상태)](v1/screenshot/스크린샷%202026-12-02%20225341.png)

PC(MES/HMI)와 미쓰비시 MELSEC PLC 사이의 **실시간 모니터링(M 비트 / D 워드)** 과 **작업지시 핸드셰이크**를 학습하기 위한 .NET 8 WPF 튜토리얼 프로젝트입니다.
실제 PLC가 없어도 **가상 시뮬레이터 드라이버**로 바로 실행할 수 있고, 같은 UI에서 **MC Protocol 3E Frame (Binary) TCP 드라이버**로 바꿔 실제 장비에 연결할 수도 있습니다.

> 이 문서는 코드를 수정·확장할 개발자를 위한 가이드입니다.
> 기능을 더 자세히 설명한 자료는 [v1/분석결과_261101.md](v1/분석결과_261101.md), 처음 생성할 때 쓴 요구사항 명세는 [v1/prompt.md](v1/prompt.md)를 참고하세요.

---

## 목차

1. [저장소 구조](#1-저장소-구조)
2. [개발 환경 및 빌드/실행](#2-개발-환경-및-빌드실행)
3. [아키텍처 개요](#3-아키텍처-개요)
4. [계층별 상세](#4-계층별-상세)
5. [PLC 메모리 맵](#5-plc-메모리-맵)
6. [작업지시 핸드셰이크 시퀀스](#6-작업지시-핸드셰이크-시퀀스)
7. [MC Protocol 3E Binary 패킷 구조](#7-mc-protocol-3e-binary-패킷-구조)
8. [데이터 변환 규칙 (Word Split / Endianness)](#8-데이터-변환-규칙-word-split--endianness)
9. [확장 가이드](#9-확장-가이드)
10. [실제 PLC 연결 시 체크리스트](#10-실제-plc-연결-시-체크리스트)
11. [트러블슈팅](#11-트러블슈팅)
12. [알려진 제약 및 개선 후보](#12-알려진-제약-및-개선-후보)

---

## 1. 저장소 구조

```text
plc_tutorial/
├── .gitignore                          # bin/obj/.vs 등 빌드·IDE 산출물 제외
├── README.md                           # (이 문서)
└── v1/                                 # 튜토리얼 1차 버전
    ├── plc-monitoring-tutorial.sln     # 솔루션 파일
    ├── prompt.md                       # 프로젝트 생성 요구사항 명세
    ├── 분석결과_261101.md               # 프로젝트 상세 분석 보고서
    └── PlcMonitoringTutorial/          # WPF 단일 프로젝트
        ├── PlcMonitoringTutorial.csproj
        ├── App.xaml / App.xaml.cs      # 진입점 (StartupUri = Views/MainWindow.xaml)
        ├── AssemblyInfo.cs
        ├── Core/                       # 인터페이스 · 모델 · 데이터 변환
        │   ├── IPlcDriver.cs
        │   ├── PlcConnectionState.cs
        │   ├── PlcDataConverter.cs
        │   └── PlcTag.cs
        ├── Drivers/                    # IPlcDriver 구현체
        │   ├── VirtualPlcDriver.cs
        │   └── McProtocolPlcDriver.cs
        ├── Services/
        │   └── PlcPollingService.cs    # 주기 폴링 + I/O 직렬화
        ├── ViewModels/
        │   └── MainViewModel.cs
        └── Views/
            ├── MainWindow.xaml         # 다크 테마 HMI 대시보드
            └── MainWindow.xaml.cs      # 창 종료 시 Dispose만 수행
```

`v1/` 폴더는 버전별 스냅샷 구조를 전제로 합니다. 큰 구조 변경은 `v2/`처럼 새 폴더로 분리하는 방식을 권장합니다.

---

## 2. 개발 환경 및 빌드/실행

### 요구 사항

| 항목 | 버전 / 비고 |
| :--- | :--- |
| OS | Windows 10/11 (WPF는 Windows 전용) |
| .NET SDK | 8.0 이상 (`TargetFramework = net8.0-windows`) — 상위 SDK로도 빌드 가능 |
| 실행 런타임 | .NET 8 Desktop Runtime |
| IDE | Visual Studio 2022 이상 (WPF 워크로드), 또는 VS Code + C# Dev Kit |
| NuGet | `CommunityToolkit.Mvvm` 8.2.2 (복원 시 자동 설치) |

### CLI 빌드/실행

```bash
cd v1
dotnet restore
dotnet build plc-monitoring-tutorial.sln
dotnet run --project PlcMonitoringTutorial
```

### Visual Studio

`v1/plc-monitoring-tutorial.sln`을 열고 `PlcMonitoringTutorial`을 시작 프로젝트로 지정한 뒤 F5를 누릅니다.

### 빠른 동작 확인 (가상 시뮬레이터)

1. 상단 드라이버를 **Virtual Simulator**로 두고 **[Connect]** 를 누릅니다. 가상 드라이버는 IP/Port를 무시합니다.
2. Heartbeat(M0) 표시가 약 500ms마다 깜빡이는지 확인합니다.
3. 오른쪽 **작업지시 전송** 버튼을 누르면 M100 → M101 핸드셰이크가 진행되고, D210(생산 실적)이 올라가기 시작합니다.
4. 왼쪽 패널에서 **M105(알람)** 를 ON으로 바꾸면 생산 시뮬레이션이 일시정지됩니다.

> 테스트 프로젝트는 아직 없습니다. 변경 후에는 위 시나리오를 수동 회귀 테스트로 사용하세요.

---

## 3. 아키텍처 개요

MVVM과 Strategy 패턴을 조합한 4계층 구조입니다. 상위 계층은 `IPlcDriver` 추상화에만 의존하므로 드라이버 구현체를 바꿔도 UI와 서비스 코드는 수정할 필요가 없습니다.

```mermaid
flowchart TB
    V["Views/MainWindow.xaml"] <-->|Binding / RelayCommand| VM["ViewModels/MainViewModel"]
    VM -->|Connect / Read / Write| SVC["Services/PlcPollingService<br/>PeriodicTimer + SemaphoreSlim(1,1)"]
    SVC -->|PollUpdated(PlcPollSnapshot)| VM
    VM --> CONV["Core/PlcDataConverter"]
    SVC --> IF["Core/IPlcDriver"]
    IF -.구현.- VIRT["Drivers/VirtualPlcDriver<br/>인메모리 M[10000], D[10000]"]
    IF -.구현.- MC["Drivers/McProtocolPlcDriver<br/>TCP 3E Binary"]
```

### 데이터 흐름

| 흐름 | 경로 |
| :--- | :--- |
| **주기 읽기** | `PlcPollingService.RunPollingLoopAsync` → `PollOnceAsync` (M0, M100×10, D200×20 일괄 읽기) → `PollUpdated` 이벤트 → `MainViewModel.OnPollUpdated` → `Dispatcher.InvokeAsync`로 UI 스레드에서 `PlcTag` 갱신 |
| **사용자 쓰기** | View 버튼 → `[RelayCommand]` → `PlcPollingService.WriteXxxAsync` (세마포어 획득) → `IPlcDriver` |
| **로그** | `IPlcDriver.LogMessage` → `PlcPollingService.LogMessage` → `MainViewModel.AddLog` → `CommunicationLogs` (최대 300줄) |
| **종료** | `MainWindow.OnClosing` → `MainViewModel.Dispose` → `PlcPollingService.Dispose` (폴링 취소, 드라이버·세마포어 해제) |

---

## 4. 계층별 상세

### 4.1 Core

| 파일 | 역할 |
| :--- | :--- |
| [IPlcDriver.cs](v1/PlcMonitoringTutorial/Core/IPlcDriver.cs) | 드라이버 계약. `ConnectAsync` / `DisconnectAsync`, M 비트(`ReadBitAsync`, `ReadBitsAsync`, `WriteBitAsync`), D 워드(`ReadWordsAsync`, `WriteWordsAsync`), `LogMessage` 이벤트. `IDisposable` 상속 |
| [PlcConnectionState.cs](v1/PlcMonitoringTutorial/Core/PlcConnectionState.cs) | `Disconnected` / `Connecting` / `Connected` / `Error` |
| [PlcDataConverter.cs](v1/PlcMonitoringTutorial/Core/PlcDataConverter.cs) | `short[]` 워드 ↔ `short`·`ushort`·`int`·`float`·ASCII 변환 (정적 클래스, 8절 참고) |
| [PlcTag.cs](v1/PlcMonitoringTutorial/Core/PlcTag.cs) | UI 바인딩용 태그 모델(`ObservableObject`). `WordValue`가 바뀌면 `HexValue`·`UnsignedValue`·`AsciiCharPreview`도 변경 알림을 보냄. `PlcDataType` enum 정의 포함 |

### 4.2 Drivers

**[VirtualPlcDriver.cs](v1/PlcMonitoringTutorial/Drivers/VirtualPlcDriver.cs)** — 하드웨어 없이 현장 시나리오를 재현합니다.

- `bool[10000]` / `short[10000]` 메모리를 `lock (_syncRoot)`로 보호합니다. 주소 범위는 `M0~M9999`, `D0~D9999`입니다.
- 초기값(`InitializeDefaultMemory`): D200~204 = `"READY_LOT"`, D205 = 500, D206~207 = 125.5f, D208~209 = 25.0f, M103 = ON
- 500ms 시뮬레이션 루프(`RunSimulationLoopAsync`):
  - M0 Heartbeat를 반전합니다.
  - `M102 && !M105`이면: 현재 온도(D208~209)를 설정 온도 ±0.3으로 갱신하고, D210/D211을 +1, 1초마다 D212~213(Int32)을 +1 합니다.
  - D210이 D205에 도달하면 M104를 ON, M102를 OFF로 바꿉니다.
- 핸드셰이크 응답: M100이 ON으로 쓰이면 0.5초 뒤 D210/D211을 초기화하고 **M101(Ack)·M102를 ON**, M104를 OFF로 바꿉니다. M100이 OFF로 쓰이면 0.2초 뒤 M101을 OFF로 되돌립니다.

**[McProtocolPlcDriver.cs](v1/PlcMonitoringTutorial/Drivers/McProtocolPlcDriver.cs)** — 외부 라이브러리 없이 `TcpClient`/`NetworkStream`만으로 구현한 3E Binary 드라이버입니다.

- 소켓 옵션: `NoDelay = true`, Send/Receive Timeout 3000ms
- `Build3ERequestPacket`: 21바이트 헤더 + 쓰기 페이로드를 조립합니다 (7절 참고).
- `SendAndReceiveAsync`: 9바이트 헤더를 먼저 읽고 길이 필드만큼 본문을 읽은 뒤(`ReadExactBytesAsync`로 TCP 단편화 대응) 서브헤더 `D0 00`과 EndCode `0x0000`을 검증합니다.
- 비트 송수신은 1바이트에 2점을 담는 니블 패킹입니다 (짝수 인덱스 = `0x10`, 홀수 인덱스 = `0x01`).
- 지원 디바이스: **M (`0x90`), D (`0xA8`)**, 10진수 주소만 지원합니다.

### 4.3 Services — [PlcPollingService.cs](v1/PlcMonitoringTutorial/Services/PlcPollingService.cs)

- **I/O 직렬화**: 소켓은 요청-응답(반이중) 구조이므로 폴링, 수동 R/W, 핸드셰이크 등 **모든 드라이버 호출이 `SemaphoreSlim(1,1)` 안에서 실행**됩니다. 새 드라이버 호출 경로를 추가할 때도 반드시 이 서비스의 래퍼를 거쳐야 합니다.
- **폴링 루프**: `PeriodicTimer`(기본 200ms, `Math.Clamp`로 100~2000ms 제한)를 씁니다. 연결 직후 1회 즉시 스캔하고, 주기가 바뀌면 다음 틱에서 타이머를 다시 만듭니다.
- **스냅샷**: `PlcPollSnapshot(HeartbeatM0, MBits100To109, DWords200To219, Timestamp)` 불변 레코드를 `PollUpdated`로 발행합니다. **이 이벤트는 백그라운드 스레드에서 발생**합니다.
- 폴링 중 예외가 나면 `[Polling Error]` 로그만 남기고 루프는 계속 돕니다. 자동 재연결은 없습니다.

### 4.4 ViewModel — [MainViewModel.cs](v1/PlcMonitoringTutorial/ViewModels/MainViewModel.cs)

CommunityToolkit.Mvvm 소스 생성기(`[ObservableProperty]`, `[RelayCommand]`)를 사용합니다. 클래스는 반드시 `partial`이어야 합니다.

| 커맨드 | 동작 |
| :--- | :--- |
| `ConnectCommand` / `DisconnectCommand` | 선택한 드라이버를 생성(문자열이 `"Virtual"`로 시작하면 가상)해 서비스에 연결 |
| `ToggleBitCommand` / `SetBitOnCommand` / `SetBitOffCommand` | M 태그 개별 제어 (`PlcTag`를 CommandParameter로 전달) |
| `ManualReadCommand` / `ManualWriteCommand` | 시작 주소와 `PlcDataType`(Int16/Int32/Float/Ascii)을 지정한 수동 R/W |
| `SendWorkOrderSequenceCommand` | 4-Step 핸드셰이크 (6절) |
| `ClearLogsCommand` | 로그 초기화 |

- 태그 목록(설명 포함)은 `InitializeTagTables()`에서 정의합니다.
- `OnPollUpdated`에서 D200~219를 해석해 KPI 요약(LOT, 목표 수량, 온도, 실적, 가동 시간)과 각 행의 `DisplayValue`를 계산합니다.

### 4.5 View — [MainWindow.xaml](v1/PlcMonitoringTutorial/Views/MainWindow.xaml)

1560×920 다크 테마 대시보드입니다. `DataContext`는 XAML에서 `MainViewModel`로 직접 생성합니다.
영역 구성: **Top Bar**(드라이버·IP·Port·주기·연결 LED·Heartbeat) / **Left**(M100~M109 제어) / **Center**(KPI 카드 · D200~D219 DataGrid · 수동 R/W) / **Right**(작업지시 데모 · 통신 로그).
코드비하인드에는 `OnClosing`의 `Dispose` 호출만 둡니다. 로직은 ViewModel에 작성하세요.

---

## 5. PLC 메모리 맵

### M (Bit)

| 주소 | 방향 | 의미 |
| :---: | :---: | :--- |
| M0 | PLC→PC | Heartbeat (500ms 토글) |
| M100 | PC→PLC | 작업지시 요청 (Req) |
| M101 | PLC→PC | 작업지시 수신 확인 (Ack) |
| M102 | 상태 | 설비 가동 중 |
| M103 | 상태 | 자동 운전 모드 (기본 ON) |
| M104 | 상태 | 목표 수량 생산 완료 |
| M105 | 알람 | 이상 / 비상정지 (ON이면 생산 정지) |
| M106~M109 | 상태 | 원점 복귀, 도어 인터록, 자재 감지, 컨베이어 (테스트용) |

### D (Word)

| 주소 | 크기 | 타입 | 의미 |
| :---: | :---: | :---: | :--- |
| D200~D204 | 5W | ASCII | LOT ID (최대 10자) |
| D205 | 1W | Int16 | 목표 수량 |
| D206~D207 | 2W | Float | 설정 온도 |
| D208~D209 | 2W | Float | 현재 온도 |
| D210 | 1W | Int16 | 생산 실적 |
| D211 | 1W | Int16 | 양품 수량 |
| D212~D213 | 2W | Int32 | 누적 가동 시간(초) |
| D214~D219 | 각 1W | Int16 | 예비 (불량, 상태 코드, RPM, 압력 등) |

> 맵을 바꿀 때는 **세 곳을 함께** 수정해야 합니다: `PlcPollingService.PollOnceAsync`(읽기 범위), `MainViewModel.InitializeTagTables`·`OnPollUpdated`(표시·해석), `VirtualPlcDriver`(초기값·시뮬레이션).

---

## 6. 작업지시 핸드셰이크 시퀀스

`MainViewModel.SendWorkOrderSequenceAsync`는 데이터 파손(Data Tear)을 막는 표준 패턴인 **"데이터 먼저, 트리거는 나중에"** 를 구현합니다.

```mermaid
sequenceDiagram
    participant PC as PC (MainViewModel)
    participant PLC as PLC
    PC->>PLC: Step 0. M100 = OFF (초기화)
    PC->>PLC: Step 1. D200~204 LOT, D205 수량, D206~207 온도 Write
    PC->>PLC: Step 2. M100 = ON (요청)
    loop 100ms 간격, 최대 5초
        PC->>PLC: Step 3. Read M101
    end
    PLC-->>PC: M101 = ON (Ack)
    PC->>PLC: Step 4. M100 = OFF
    PLC-->>PLC: M101 = OFF 복귀
```

- 5초 안에 M101이 ON이 되지 않으면 M100을 OFF로 롤백하고 타임아웃을 로그에 남깁니다.
- `IsHandshakeRunning` 플래그로 중복 실행을 막습니다.
- 실제 PLC에 연결할 때는 **PLC 래더에도 같은 Ack 로직(M100 ON → 데이터 수신 → M101 ON, M100 OFF → M101 OFF)이 있어야** 합니다.

---

## 7. MC Protocol 3E Binary 패킷 구조

### 요청 (21바이트 + 쓰기 데이터, 모든 다바이트 필드는 Little-Endian)

| Byte | 필드 | 값 |
| :---: | :--- | :--- |
| 0~1 | Subheader | `50 00` |
| 2 | Network No. | `00` |
| 3 | PC No. | `FF` |
| 4~5 | Dest. Module I/O | `FF 03` |
| 6 | Dest. Station | `00` |
| 7~8 | Data Length | 12 + 쓰기 바이트 수 |
| 9~10 | Monitoring Timer | `10 00` (16 × 250ms = 4초) |
| 11~12 | Command | Read `01 04` / Write `01 14` |
| 13~14 | Subcommand | Word `00 00` / Bit `01 00` |
| 15~17 | Head Device No. | 24-bit 주소 (예: D200 → `C8 00 00`) |
| 18 | Device Code | M `90` / D `A8` |
| 19~20 | Points | 읽기/쓰기 점수 |
| 21~ | Write Data | 쓰기 명령일 때만 |

### 응답

`D0 00` + Access Route(5B) + Data Length(2B) + **EndCode(2B)** + Read Data.
EndCode가 `0x0000`이 아니면 `InvalidOperationException`이 발생합니다. 에러 코드의 의미는 미쓰비시 MC 프로토콜 매뉴얼에서 확인하세요.

### 예시: D200부터 20워드 읽기

```text
TX: 50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 C8 00 00 A8 14 00
```

---

## 8. 데이터 변환 규칙 (Word Split / Endianness)

D 레지스터 1개는 16비트입니다. 32비트 이상 값은 **하위 워드를 앞 주소, 상위 워드를 뒤 주소**에 저장합니다(Little-Endian).

| 타입 | 워드 수 | 메서드 | 규칙 |
| :--- | :---: | :--- | :--- |
| Int16 / UInt16 | 1 | `FromInt16` / `ToInt16`, `ToUInt16` | 1:1 |
| Int32 | 2 | `FromInt32` / `ToInt32` | `low | (high << 16)`. 병합 시 `(ushort)` 캐스팅으로 부호 확장을 방지 |
| Float | 2 | `FromFloat` / `ToFloat` | IEEE 754 바이트 `[B0,B1]` → Low, `[B2,B3]` → High (125.5f → `0x0000`, `0x42FB`) |
| ASCII | N | `FromAscii(text, n)` / `ToAscii(words, offset, n)` | 워드당 2글자, Low Byte = 앞 글자. 남는 공간은 `0x00`으로 채움. 읽을 때는 첫 `0x00`에서 종료 |

- `ToXxx`는 `ReadOnlySpan<short>` + offset을 받으므로 스냅샷 배열에서 바로 잘라 쓸 수 있습니다: `PlcDataConverter.ToFloat(d.AsSpan(6, 2), 0)`
- ASCII는 한글 등 비ASCII 문자를 지원하지 않습니다(`Encoding.ASCII`가 `?`로 치환).

---

## 9. 확장 가이드

### 9.1 새 PLC 드라이버 추가 (예: Modbus TCP, LS XGT, Siemens S7)

1. `Drivers/`에 `IPlcDriver`를 구현한 클래스를 추가합니다.
   - 주소 문자열(`"M100"`, `"D200"`)을 해당 프로토콜 주소 체계로 매핑합니다.
   - 내부에서 동시성 제어를 따로 할 필요는 없습니다. 서비스가 직렬화합니다.
   - 송수신 내용은 `LogMessage`로 보내되, 폴링 경로에서는 로그를 줄이세요 (12절의 로그 폭주 참고).
   - 실패하면 `ConnectAsync`는 `false`를 반환하고, R/W는 예외를 던집니다.
2. `MainViewModel.DriverOptions`에 표시 이름을 추가합니다.
3. `MainViewModel.ConnectAsync`의 드라이버 생성 분기를 `switch`로 확장합니다.

### 9.2 폴링 영역 / 태그 추가

1. `PlcPollSnapshot`에 필드를 추가하고 `PollOnceAsync`에서 **블록 단위로** 읽습니다. 점별로 읽으면 왕복 시간(RTT)이 그만큼 쌓입니다.
2. `MainViewModel.InitializeTagTables`에 `PlcTag`를 추가하고 `OnPollUpdated`에서 매핑합니다.
3. 가상 드라이버에서도 확인하려면 `InitializeDefaultMemory`와 시뮬레이션 루프에 값을 추가합니다.

### 9.3 새 데이터 타입 (예: Int64/Double, BCD, Big-Endian 워드 스왑)

1. `PlcDataType` enum에 값을 추가합니다.
2. `PlcDataConverter`에 `FromXxx`/`ToXxx` 쌍을 추가합니다 (기존 메서드처럼 길이 검증을 넣으세요).
3. `MainViewModel.ManualDataTypes`와 `ManualReadAsync`/`ManualWriteAsync`의 분기에 반영합니다.

### 9.4 코딩 규칙

- 네임스페이스는 file-scoped 방식, `Nullable` 활성화
- UI 바인딩 속성은 `[ObservableProperty] private T _camelCase;`, 파생 속성은 `[NotifyPropertyChangedFor]`
- 백그라운드 스레드에서 UI 컬렉션을 수정할 때는 반드시 `Application.Current.Dispatcher.InvokeAsync`를 사용
- 학습용 프로젝트이므로 프로토콜·변환 코드에는 **한글 상세 주석**을 유지

---

## 10. 실제 PLC 연결 시 체크리스트

GX Works2/3 등에서 PLC(또는 이더넷 모듈) 파라미터를 다음과 같이 설정해야 합니다.

- [ ] 통신 데이터 코드: **Binary**
- [ ] 프로토콜: **TCP**, 개방 방식 MC 프로토콜(SLMP), 포트 번호를 UI의 Port와 일치(예: 5000)
- [ ] **RUN 중 쓰기 허용** 설정 (미설정 시 쓰기 명령에서 EndCode 에러)
- [ ] PC와 PLC가 같은 서브넷에 있고 방화벽이 해당 포트를 허용
- [ ] 래더에 M100/M101 핸드셰이크 및 M0 Heartbeat 로직 구현

PLC 없이 3E 드라이버만 시험하려면 MC 프로토콜을 지원하는 PLC 시뮬레이터나 SLMP 테스트 서버를 사용하세요.

---

## 11. 트러블슈팅

| 증상 | 원인 / 조치 |
| :--- | :--- |
| `[MC 3E][ERROR] 연결 실패` | IP/Port, 이더넷 모듈 개방 설정, 방화벽을 확인합니다 |
| `비정상 MC 3E 응답 서브헤더` | PLC가 ASCII 모드이거나 4E/1E 프레임으로 설정됨 → Binary 3E로 변경 |
| `EndCode=0xC0xx` 계열 에러 | 디바이스 범위 초과, RUN 중 쓰기 금지 등 → 매뉴얼의 에러 코드 표 참고 |
| `[Polling Error] ...` 반복 | 연결 끊김. 자동 재연결이 없으므로 Disconnect 후 다시 Connect |
| 핸드셰이크 타임아웃 | PLC 래더에 M101 응답 로직이 없거나 M100 주소가 다름 |
| 화면 값이 갱신되지 않음 | `PollUpdated` 처리에서 Dispatcher를 거치지 않았는지 확인 |

---

## 12. 알려진 제약 및 개선 후보

- **MC 모드 로그 폭주**: `McProtocolPlcDriver.ReadBitsAsync`가 `count == 1`일 때 TX/RX를 로그에 남깁니다. 그런데 폴링이 매 주기 `ReadBitAsync("M0")`를 호출하므로, 200ms마다 로그 2줄이 쌓여 다른 로그를 밀어냅니다. 폴링 경로는 로그를 끄도록 플래그를 분리하는 것이 좋습니다.
- **가상 드라이버 블록 범위 검증 없음**: 시작 주소만 검사하므로 `D9995`부터 10워드를 읽으면 `Array.Copy`에서 `ArgumentException`이 발생합니다.
- **점수 상한 미검증**: 3E 일괄 읽기/쓰기는 PLC 기종별 최대 점수 제한이 있지만 드라이버에서 검사하지 않습니다.
- **디바이스 제한**: M, D만 지원합니다. X/Y(16진 주소), W, R, ZR 등은 디바이스 코드와 주소 파싱 확장이 필요합니다.
- **자동 재연결 / Heartbeat 감시 없음**: M0 토글이 멈춰도 상태가 `Error`로 바뀌지 않습니다.
- **`_handshakeInProgress`** (가상 드라이버)는 lock 밖에서 읽고 씁니다. 학습용으로는 문제없지만 엄밀한 스레드 안전성은 보장하지 않습니다.
- **테스트 부재**: `PlcDataConverter`와 `Build3ERequestPacket`은 순수 함수라서 xUnit 단위 테스트를 붙이기 가장 쉬운 대상입니다.
- 설정(IP, Port, 주기, 메모리 맵)이 코드에 하드코딩되어 있습니다. `appsettings.json`으로 분리하는 것을 고려하세요.
