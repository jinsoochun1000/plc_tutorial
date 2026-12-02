# Role & Objective
당신은 산업용 자동화(FA) 및 제조실행시스템(MES) 설비 인터페이스 개발 전문가입니다.
C# (.NET 8 이상) 및 WPF (MVVM 패턴, CommunityToolkit.Mvvm 활용)를 사용하여 **PLC 실시간 모니터링 및 작업 지시(M 메모리 Bit, D 메모리 Word 읽기/쓰기) 튜토리얼 프로젝트**를 생성하십시오.

실제 PLC 장비가 없는 로컬 개발 환경에서도 즉시 실행하고 학습할 수 있도록 `IPlcDriver` 인터페이스를 설계하고, **1) 가상 시뮬레이터 드라이버(VirtualPlcDriver)**와 **2) 실제 TCP/IP 소켓 기반 MC Protocol 드라이버(McProtocolPlcDriver - 3E Frame Binary 기준)**를 모두 구현하여 UI에서 전환(Toggle)할 수 있도록 구성해 주십시오.

---

# 1. Solution & Project Structure
솔루션 이름: `plc-monitoring-tutorial`
단일 실행 학습이 용이하도록 깔끔한 폴더 구조를 가진 단일 WPF 프로젝트(`PlcMonitoringTutorial`) 또는 계층 분리 구조로 작성하되, 누락된 코드(생략 `// ...`) 없이 전체 실행 가능한 코드를 제시하십시오.

- `Core/` (Interfaces & Models)
  - `IPlcDriver.cs`: PLC 통신 추상화 인터페이스
  - `PlcTag.cs`: 메모리 주소, 데이터 타입(Bit, Int16, Int32, Float, ASCII), 현재 값, 설명 등을 담는 모델
  - `PlcConnectionState.cs`: 연결 상태 Enum (Disconnected, Connecting, Connected, Error)
- `Drivers/` (Implementations)
  - `VirtualPlcDriver.cs`: 로컬 메모리(Dictionary/Array) 기반 가상 PLC. Heartbeat 자동 토글 및 작업지시 트리거 시 가상 응답 시뮬레이션 로직 포함.
  - `McProtocolPlcDriver.cs`: 미쓰비시 Q/L/iQ-R 시리즈 호환 3E Frame Binary TCP/IP 소켓 통신 구현체 (학습용 핵심 패킷 빌더 및 파서 주석 상세 포함).
- `Services/`
  - `PlcPollingService.cs`: `PeriodicTimer` 및 `CancellationToken`을 활용한 비동기 고속 폴링 엔진 (UI 스레드 블로킹 방지 및 읽기/쓰기 스레드 동기화 `SemaphoreSlim` 적용).
- `ViewModels/`
  - `MainViewModel.cs`: 연결 제어, 폴링 주기 설정, M/D 메모리 모니터링 리스트, 수동 Read/Write, MES 작업지시 시퀀스 데모 제어.
- `Views/`
  - `MainWindow.xaml`: 다크 테마 기반의 직관적인 산업용 HMI/대시보드 스타일 UI.

---

# 2. Core Functional Requirements

## A. `IPlcDriver` 인터페이스 명세
모든 메서드는 비동기(`Task`) 및 `CancellationToken`을 지원해야 합니다.
- `Task<bool> ConnectAsync(string ip, int port, CancellationToken ct = default)`
- `Task DisconnectAsync()`
- **M 메모리 (Bit 영역 - 릴레이/플래그 제어)**
  - `Task<bool> ReadBitAsync(string address, CancellationToken ct = default)` (예: "M100")
  - `Task<bool[]> ReadBitsAsync(string startAddress, ushort count, CancellationToken ct = default)` (연속 블록 읽기)
  - `Task WriteBitAsync(string address, bool value, CancellationToken ct = default)`
- **D 메모리 (Word 영역 - 16bit 레지스터 기준 데이터 읽기/쓰기)**
  - `Task<short[]> ReadWordsAsync(string startAddress, ushort count, CancellationToken ct = default)` (예: "D200"부터 N워드)
  - `Task WriteWordsAsync(string startAddress, short[] values, CancellationToken ct = default)`
- **Data Helper / Converter (`PlcDataConverter` 정적 클래스 분리)**
  - D 메모리 1 Word (`short`/`ushort`) 변환
  - D 메모리 2 Words ↔ `int` (32-bit DInt, Little-Endian 기준) 변환
  - D 메모리 2 Words ↔ `float` (32-bit Real) 변환
  - D 메모리 N Words ↔ `string` (ASCII 문자열, 예: 품목코드/LOT 번호 10자리 = 5 Words, 2바이트 영문 조합) 변환

## B. 실시간 모니터링 및 스레드 안전성 (Polling & Concurrency)
- TCP 소켓 통신은 요청-응답(Request-Response) 구조이므로, **백그라운드 폴링(Read)과 사용자의 수동/자동 지시(Write)가 동시에 소켓에 접근하지 않도록 `SemaphoreSlim(1, 1)`으로 동기화**하십시오.
- `PeriodicTimer`(기본값 200ms, UI에서 100ms ~ 2000ms 변경 가능)를 사용하여 등록된 M 메모리 영역(예: `M100`~`M109`)과 D 메모리 영역(예: `D200`~`D219`)을 블록 단위로 읽어와 UI 바인딩 속성을 업데이트하십시오.

## C. 실무형 튜토리얼 시나리오 (Handshake & 작업지시 데모)
단순 단발성 Read/Write뿐만 아니라, 실제 현장 설비 인터페이스에서 가장 많이 쓰는 **[PC → PLC 작업지시 핸드셰이크 시퀀스]** 버튼과 자동 시뮬레이션 로직을 포함하십시오.
1. **지시 데이터 Write (D 메모리):**
   - `D200` ~ `D204` (5 Words): 작업지시 번호 / LOT ID (ASCII String, 예: `"WO261101A"`)
   - `D205` (1 Word): 목표 수량 (`short`, 예: `500`)
   - `D206` ~ `D207` (2 Words): 설정 온도/속도 파라미터 (`float`, 예: `125.5f`)
2. **지시 트리거 ON (M 메모리):**
   - 데이터 쓰기 완료 후 `M100` (PC 작업지시 요청 비트)을 `ON (true)`으로 변경.
3. **PLC 응답 시뮬레이션 (`VirtualPlcDriver` 내부 동작):**
   - 가상 드라이버는 `M100 == true`를 감지하면 0.5초 뒤 `M101` (PLC 수신 확인 응답 Ack 비트)을 `ON`으로 켜고, `D210` (현재 생산 실적 카운트)을 주기적으로 증가시키며 `M102` (설비 가동 중 상태 비트)를 `ON`으로 변경.
4. **PC 핸드셰이크 완료:**
   - PC가 `M101 == true`를 확인하면 `M100`을 `OFF (false)`로 초기화하고 로그를 기록.

---

# 3. UI/UX Layout (`MainWindow.xaml`)
한 화면에서 학습과 테스트가 모두 가능하도록 4개 영역으로 분할하십시오.
1. **Top Bar (연결 및 드라이버 설정):**
   - 드라이버 선택 콤보박스 (`Virtual Simulator` / `Mitsubishi MC Protocol 3E`)
   - IP Address (`127.0.0.1`), Port (`5000`), Polling Interval (`200ms`) 입력창
   - `[Connect]` / `[Disconnect]` 버튼 및 연결 상태 LED 인디케이터 (녹색/적색), Heartbeat(`M0`) 깜빡임 표시
2. **Left Panel (M 메모리 - Bit 모니터링 및 제어):**
   - `M100` ~ `M109` 리스트 (주소, 명칭, 현재 상태 ON/OFF 램프, `[Toggle]` 또는 `[ON]`/`[OFF]` 개별 제어 버튼)
3. **Center Panel (D 메모리 - Word 모니터링 및 데이터 타입별 읽기/쓰기):**
   - `D200` ~ `D219` 실시간 모니터링 그리드 (주소, Raw Hex 값, Signed Int16 값, 설명)
   - 개별/블록 읽기 쓰기 테스트 박스: 시작 주소(예: `D200`), 데이터 타입 선택(`Int16`, `Int32`, `Float`, `ASCII String`), 값 입력 후 `[Write]` / `[Read]` 버튼
4. **Right/Bottom Panel (작업지시 시퀀스 테스트 & 통신 패킷/이벤트 로그):**
   - **[MES 작업지시 전송 데모]** 입력 폼 (LOT 번호, 목표수량, 설정값 입력 후 `[작업지시 전송 (D Write -> M100 Trigger)]` 실행 버튼)
   - **실시간 통신 로그 뷰어 (`ListBox` 또는 `TextBox`):** 타임스탬프, 송수신 내용(TX/RX Hex 패킷 또는 명령 요약), 핸드셰이크 진행 단계를 출력하고 `[Clear Log]` 버튼 제공.

---

# 4. Deliverables & Coding Guidelines
1. 각 파일의 전체 소스 코드를 생략 없이 작성하십시오.
2. 초보자도 M/D 메모리 구조와 바이트 오더(Endianness), 워드 분할(Word Split) 개념을 명확히 이해할 수 있도록 `PlcDataConverter.cs`와 `McProtocolPlcDriver.cs`의 패킷 조립 부분에 **상세한 한글 주석**을 작성하십시오.
3. 프로젝트 생성 후 바로 빌드 및 실행할 수 있는 CLI 명령어(`dotnet new wpf ...`)와 파일 배치 가이드를 맨 앞에 요약해 주십시오.