using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PlcMonitoringTutorial.Core;
using PlcMonitoringTutorial.Drivers;
using PlcMonitoringTutorial.Services;

namespace PlcMonitoringTutorial.ViewModels;

/// <summary>
/// 메인 대시보드 ViewModel입니다.
/// CommunityToolkit.Mvvm의 ObservableObject 및 Source Generator([ObservableProperty], [RelayCommand])를 활용합니다.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly PlcPollingService _pollingService;

    // =========================================================================
    // 1. Top Bar: 드라이버 선택 및 연결/폴링 설정 속성
    // =========================================================================

    public ObservableCollection<string> DriverOptions { get; } = new()
    {
        "Virtual Simulator",
        "Mitsubishi MC Protocol 3E"
    };

    [ObservableProperty]
    private string _selectedDriverOption = "Virtual Simulator";

    [ObservableProperty]
    private string _ipAddress = "127.0.0.1";

    [ObservableProperty]
    private int _port = 5000;

    [ObservableProperty]
    private int _pollingIntervalMs = 200;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected))]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    [NotifyPropertyChangedFor(nameof(ConnectionStateText))]
    private PlcConnectionState _connectionState = PlcConnectionState.Disconnected;

    [ObservableProperty]
    private bool _heartbeatM0;

    [ObservableProperty]
    private string _lastPollTimeText = "--:--:--.---";

    public bool IsConnected => ConnectionState == PlcConnectionState.Connected;

    public bool CanConnect => ConnectionState != PlcConnectionState.Connected &&
                              ConnectionState != PlcConnectionState.Connecting;

    public string ConnectionStateText => ConnectionState switch
    {
        PlcConnectionState.Disconnected => "DISCONNECTED",
        PlcConnectionState.Connecting => "CONNECTING...",
        PlcConnectionState.Connected => "CONNECTED (POLLING)",
        PlcConnectionState.Error => "COMM ERROR",
        _ => "UNKNOWN"
    };

    // =========================================================================
    // 2. Left & Center Panel: M 메모리(M100~M109) / D 메모리(D200~D219) 컬렉션
    // =========================================================================

    public ObservableCollection<PlcTag> MBitTags { get; } = new();

    public ObservableCollection<PlcTag> DWordTags { get; } = new();

    // D 메모리 주요 영역 실시간 해석 요약 표시용 속성
    [ObservableProperty]
    private string _currentLotIdSummary = "-";

    [ObservableProperty]
    private short _currentTargetQtySummary;

    [ObservableProperty]
    private float _currentTargetTempSummary;

    [ObservableProperty]
    private float _currentActualTempSummary;

    [ObservableProperty]
    private short _currentProdCountSummary;

    [ObservableProperty]
    private int _currentRunTimeSummary;

    // =========================================================================
    // 3. Center Bottom: 수동 개별/블록 Read & Write 테스트 영역 속성
    // =========================================================================

    public ObservableCollection<PlcDataType> ManualDataTypes { get; } = new()
    {
        PlcDataType.Int16,
        PlcDataType.Int32,
        PlcDataType.Float,
        PlcDataType.Ascii
    };

    [ObservableProperty]
    private string _manualStartAddress = "D200";

    [ObservableProperty]
    private PlcDataType _selectedManualDataType = PlcDataType.Ascii;

    [ObservableProperty]
    private int _manualAsciiWordCount = 5;

    [ObservableProperty]
    private string _manualWriteValue = "LOT261101";

    [ObservableProperty]
    private string _manualReadResultText = "수동 [Read] 또는 [Write]를 실행하면 결과가 여기에 표시됩니다.";

    // =========================================================================
    // 4. Right/Bottom Panel: MES -> PLC 작업지시 핸드셰이크 데모 및 통신 로그
    // =========================================================================

    [ObservableProperty]
    private string _workOrderLotId = "WO261101A";

    [ObservableProperty]
    private short _workOrderTargetQty = 500;

    [ObservableProperty]
    private float _workOrderTargetTemp = 125.5f;

    [ObservableProperty]
    private string _handshakeStatusText = "대기 중 (작업지시 전송 버튼을 누르면 핸드셰이크가 시작됩니다)";

    [ObservableProperty]
    private bool _isHandshakeRunning;

    public ObservableCollection<string> CommunicationLogs { get; } = new();

    public MainViewModel()
    {
        _pollingService = new PlcPollingService();
        _pollingService.PollUpdated += OnPollUpdated;
        _pollingService.LogMessage += AddLog;

        InitializeTagTables();
        AddLog("[System] PLC 실시간 모니터링 및 MES 작업지시 튜토리얼 준비 완료. 상단 [Connect] 버튼을 눌러 시작하세요.");
    }

    partial void OnPollingIntervalMsChanged(int value)
    {
        int clamped = Math.Clamp(value, 100, 2000);
        _pollingService.PollingIntervalMs = clamped;
        if (IsConnected)
        {
            AddLog($"[Polling] 폴링 주기가 {clamped}ms로 변경되었습니다.");
        }
    }

    /// <summary>
    /// M100~M109 비트 태그와 D200~D219 워드 태그 초기 메타데이터를 구성합니다.
    /// </summary>
    private void InitializeTagTables()
    {
        (string Addr, string Desc)[] mDefinitions =
        {
            ("M100", "[PC->PLC] 작업지시 요청 트리거 (Work Order Req)"),
            ("M101", "[PLC->PC] 작업지시 수신 응답 (Work Order Ack)"),
            ("M102", "[PLC 상태] 설비 가동 중 (Equipment Running)"),
            ("M103", "[PLC 상태] 설비 자동 운전 모드 (Auto Mode)"),
            ("M104", "[PLC 상태] 목표 수량 생산 완료 (Target Completed)"),
            ("M105", "[PLC 알람] 설비 이상 / 비상정지 (Alarm / EMO)"),
            ("M106", "[PLC 상태] 원점 복귀 완료 (Origin Ready)"),
            ("M107", "[PLC 안전] 안전 도어 인터록 정상 (Door Closed)"),
            ("M108", "[PLC 센서] 자재 투입 감지 센서 (Material In)"),
            ("M109", "[PLC 출력] 배출 컨베이어 구동 (Conveyor Run)")
        };

        foreach (var (addr, desc) in mDefinitions)
        {
            MBitTags.Add(new PlcTag
            {
                Address = addr,
                DataType = PlcDataType.Bit,
                Description = desc,
                BitValue = false
            });
        }

        (string Addr, PlcDataType Type, string Desc)[] dDefinitions =
        {
            ("D200", PlcDataType.Ascii, "작업지시 LOT ID [Word 1/5] (문자 1~2)"),
            ("D201", PlcDataType.Ascii, "작업지시 LOT ID [Word 2/5] (문자 3~4)"),
            ("D202", PlcDataType.Ascii, "작업지시 LOT ID [Word 3/5] (문자 5~6)"),
            ("D203", PlcDataType.Ascii, "작업지시 LOT ID [Word 4/5] (문자 7~8)"),
            ("D204", PlcDataType.Ascii, "작업지시 LOT ID [Word 5/5] (문자 9~10)"),
            ("D205", PlcDataType.Int16, "작업지시 목표 수량 (Int16, EA)"),
            ("D206", PlcDataType.Float, "설정 온도/속도 [Low Word] (32-bit Float)"),
            ("D207", PlcDataType.Float, "설정 온도/속도 [High Word] (32-bit Float)"),
            ("D208", PlcDataType.Float, "현재 설비 온도 [Low Word] (32-bit Float)"),
            ("D209", PlcDataType.Float, "현재 설비 온도 [High Word] (32-bit Float)"),
            ("D210", PlcDataType.Int16, "현재 생산 실적 카운트 (Int16, EA)"),
            ("D211", PlcDataType.Int16, "양품 카운트 (Int16, EA)"),
            ("D212", PlcDataType.Int32, "누적 가동 시간(초) [Low Word] (32-bit Int32)"),
            ("D213", PlcDataType.Int32, "누적 가동 시간(초) [High Word] (32-bit Int32)"),
            ("D214", PlcDataType.Int16, "불량 카운트 (Int16, EA)"),
            ("D215", PlcDataType.Int16, "설비 상태 코드 (0:대기, 1:가동, 9:알람)"),
            ("D216", PlcDataType.Int16, "스핀들/컨베이어 RPM (Int16)"),
            ("D217", PlcDataType.Int16, "유압/공압 센서 압력 (Int16, kPa)"),
            ("D218", PlcDataType.Int16, "예비 레지스터 1 (Reserved D218)"),
            ("D219", PlcDataType.Int16, "예비 레지스터 2 (Reserved D219)")
        };

        foreach (var (addr, type, desc) in dDefinitions)
        {
            DWordTags.Add(new PlcTag
            {
                Address = addr,
                DataType = type,
                Description = desc,
                WordValue = 0,
                DisplayValue = "0"
            });
        }
    }

    // =========================================================================
    // 연결 / 해제 커맨드
    // =========================================================================

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsConnected)
            return;

        ConnectionState = PlcConnectionState.Connecting;

        IPlcDriver driver = SelectedDriverOption.StartsWith("Virtual", StringComparison.OrdinalIgnoreCase)
            ? new VirtualPlcDriver()
            : new McProtocolPlcDriver();

        AddLog($"[Connect] '{driver.DriverName}' 드라이버로 연결을 시작합니다. ({IpAddress}:{Port}, Poll={PollingIntervalMs}ms)");

        bool ok = await _pollingService.ConnectAndStartAsync(driver, IpAddress, Port, PollingIntervalMs);
        if (ok)
        {
            ConnectionState = PlcConnectionState.Connected;
            HandshakeStatusText = "PLC 연결 완료 (작업지시 전송 가능)";
        }
        else
        {
            ConnectionState = PlcConnectionState.Error;
            HandshakeStatusText = "연결 실패 (IP/Port 또는 PLC 상태를 확인하세요)";
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        await _pollingService.StopAndDisconnectAsync();
        ConnectionState = PlcConnectionState.Disconnected;
        HeartbeatM0 = false;
        HandshakeStatusText = "연결 해제됨";
        AddLog("[Disconnect] PLC 폴링 중지 및 연결 해제 완료.");
    }

    // =========================================================================
    // Left Panel: M 메모리 개별 제어 커맨드 (Toggle / ON / OFF)
    // =========================================================================

    [RelayCommand]
    private async Task ToggleBitAsync(PlcTag? tag)
    {
        if (tag == null || !EnsureConnectedWithLog())
            return;

        try
        {
            bool nextValue = !tag.BitValue;
            await _pollingService.WriteBitAsync(tag.Address, nextValue);
            tag.BitValue = nextValue;
        }
        catch (Exception ex)
        {
            AddLog($"[Error][ToggleBit {tag.Address}] {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SetBitOnAsync(PlcTag? tag)
    {
        if (tag == null || !EnsureConnectedWithLog())
            return;

        try
        {
            await _pollingService.WriteBitAsync(tag.Address, true);
            tag.BitValue = true;
        }
        catch (Exception ex)
        {
            AddLog($"[Error][SetBitOn {tag.Address}] {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task SetBitOffAsync(PlcTag? tag)
    {
        if (tag == null || !EnsureConnectedWithLog())
            return;

        try
        {
            await _pollingService.WriteBitAsync(tag.Address, false);
            tag.BitValue = false;
        }
        catch (Exception ex)
        {
            AddLog($"[Error][SetBitOff {tag.Address}] {ex.Message}");
        }
    }

    // =========================================================================
    // Center Panel: D 메모리 데이터 타입별 수동 Read / Write 커맨드
    // =========================================================================

    [RelayCommand]
    private async Task ManualWriteAsync()
    {
        if (!EnsureConnectedWithLog())
            return;

        try
        {
            string addr = ManualStartAddress.Trim().ToUpperInvariant();
            short[] wordsToWrite;

            switch (SelectedManualDataType)
            {
                case PlcDataType.Int16:
                    if (!short.TryParse(ManualWriteValue, NumberStyles.Any, CultureInfo.InvariantCulture, out short sVal))
                        throw new FormatException($"'{ManualWriteValue}'은(는) 유효한 Int16(-32768 ~ 32767) 숫자가 아닙니다.");
                    wordsToWrite = PlcDataConverter.FromInt16(sVal);
                    break;

                case PlcDataType.Int32:
                    if (!int.TryParse(ManualWriteValue, NumberStyles.Any, CultureInfo.InvariantCulture, out int iVal))
                        throw new FormatException($"'{ManualWriteValue}'은(는) 유효한 Int32 숫자가 아닙니다.");
                    wordsToWrite = PlcDataConverter.FromInt32(iVal);
                    break;

                case PlcDataType.Float:
                    if (!float.TryParse(ManualWriteValue, NumberStyles.Any, CultureInfo.InvariantCulture, out float fVal))
                        throw new FormatException($"'{ManualWriteValue}'은(는) 유효한 Float 실수가 아닙니다.");
                    wordsToWrite = PlcDataConverter.FromFloat(fVal);
                    break;

                case PlcDataType.Ascii:
                    int wordCount = Math.Clamp(ManualAsciiWordCount, 1, 20);
                    wordsToWrite = PlcDataConverter.FromAscii(ManualWriteValue, wordCount);
                    break;

                default:
                    throw new NotSupportedException("지원하지 않는 데이터 타입입니다.");
            }

            await _pollingService.WriteWordsAsync(addr, wordsToWrite);

            string hexDump = string.Join(" ", wordsToWrite.Select(w => $"0x{(ushort)w:X4}"));
            ManualReadResultText = $"[Write 완료] {addr} ({SelectedManualDataType}, {wordsToWrite.Length} Words) <= '{ManualWriteValue}' | Raw: [{hexDump}]";
            AddLog($"[Manual Write] {ManualReadResultText}");
        }
        catch (Exception ex)
        {
            ManualReadResultText = $"[Write 오류] {ex.Message}";
            AddLog($"[Error][ManualWrite] {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ManualReadAsync()
    {
        if (!EnsureConnectedWithLog())
            return;

        try
        {
            string addr = ManualStartAddress.Trim().ToUpperInvariant();
            ushort wordCount = SelectedManualDataType switch
            {
                PlcDataType.Int16 => 1,
                PlcDataType.Int32 => 2,
                PlcDataType.Float => 2,
                PlcDataType.Ascii => (ushort)Math.Clamp(ManualAsciiWordCount, 1, 20),
                _ => 1
            };

            short[] words = await _pollingService.ReadWordsAsync(addr, wordCount);
            string decodedValue = SelectedManualDataType switch
            {
                PlcDataType.Int16 => PlcDataConverter.ToInt16(words).ToString(CultureInfo.InvariantCulture),
                PlcDataType.Int32 => PlcDataConverter.ToInt32(words).ToString(CultureInfo.InvariantCulture),
                PlcDataType.Float => PlcDataConverter.ToFloat(words).ToString("F3", CultureInfo.InvariantCulture),
                PlcDataType.Ascii => $"\"{PlcDataConverter.ToAscii(words, 0, wordCount)}\"",
                _ => string.Empty
            };

            string hexDump = string.Join(" ", words.Select(w => $"0x{(ushort)w:X4}"));
            ManualReadResultText = $"[Read 성공] {addr} ({SelectedManualDataType}, {wordCount} Words) => {decodedValue} | Raw: [{hexDump}]";
            AddLog($"[Manual Read] {ManualReadResultText}");
        }
        catch (Exception ex)
        {
            ManualReadResultText = $"[Read 오류] {ex.Message}";
            AddLog($"[Error][ManualRead] {ex.Message}");
        }
    }

    // =========================================================================
    // Right Panel: [실무 핵심] PC -> PLC 작업지시 핸드셰이크 시퀀스 데모
    // =========================================================================

    /// <summary>
    /// 실제 제조 현장의 MES/설비 인터페이스에서 표준으로 사용하는 4-Step 핸드셰이크 시퀀스를 수행합니다.
    /// 
    /// [Step 1] D 메모리 데이터 Write:
    ///          - D200~D204 (5 Words): 작업지시 번호 / LOT ID (ASCII String)
    ///          - D205      (1 Word) : 목표 수량 (short)
    ///          - D206~D207 (2 Words): 설정 온도/속도 파라미터 (float)
    /// [Step 2] M100 (PC 작업지시 요청 트리거 비트) ON (true)
    /// [Step 3] PLC가 데이터를 읽고 M101 (PLC 수신 확인 Ack 비트)을 ON (true)으로 켤 때까지 대기 (Timeout 5초)
    /// [Step 4] M101 == true 확인 즉시 PC는 M100 (요청 비트)을 OFF (false)로 초기화하여 핸드셰이크 완료
    /// </summary>
    [RelayCommand]
    private async Task SendWorkOrderSequenceAsync()
    {
        if (!EnsureConnectedWithLog() || IsHandshakeRunning)
            return;

        IsHandshakeRunning = true;
        try
        {
            AddLog("==================================================================");
            AddLog($"[Handshake 시작] MES 작업지시 전송 시퀀스 개시 (LOT={WorkOrderLotId}, 목표수량={WorkOrderTargetQty}, 설정온도={WorkOrderTargetTemp:F1}℃)");

            // 안전 확인: 시작 전 M100이 켜져 있다면 먼저 OFF로 초기화
            HandshakeStatusText = "[Step 0/4] 핸드셰이크 초기 상태 점검 (M100 OFF 초기화)...";
            await _pollingService.WriteBitAsync("M100", false);

            // -----------------------------------------------------------------
            // Step 1: 작업지시 데이터 D 메모리 Write (D200~D204, D205, D206~D207)
            // -----------------------------------------------------------------
            HandshakeStatusText = "[Step 1/4] D200~D207 작업지시 데이터(LOT/수량/온도) Write 중...";

            short[] lotWords = PlcDataConverter.FromAscii(WorkOrderLotId, 5);      // D200~D204 (5 Words)
            short[] qtyWords = PlcDataConverter.FromInt16(WorkOrderTargetQty);     // D205 (1 Word)
            short[] tempWords = PlcDataConverter.FromFloat(WorkOrderTargetTemp);   // D206~D207 (2 Words)

            await _pollingService.WriteWordsAsync("D200", lotWords);
            await _pollingService.WriteWordsAsync("D205", qtyWords);
            await _pollingService.WriteWordsAsync("D206", tempWords);

            AddLog($"[Handshake Step 1] D 메모리 쓰기 완료 -> D200~D204='{WorkOrderLotId}', D205={WorkOrderTargetQty}, D206~D207={WorkOrderTargetTemp:F1}");

            // -----------------------------------------------------------------
            // Step 2: 지시 트리거 M100 ON
            // -----------------------------------------------------------------
            HandshakeStatusText = "[Step 2/4] M100(PC 작업지시 요청 비트) ON 전송! PLC Ack(M101) 대기 중...";
            await _pollingService.WriteBitAsync("M100", true);
            AddLog("[Handshake Step 2] M100(PC 작업지시 요청 트리거) = ON(1) 설정 완료. PLC의 M101 응답 대기...");

            // -----------------------------------------------------------------
            // Step 3: PLC Ack 응답(M101 == true) 감시 (최대 5초 타임아웃)
            // -----------------------------------------------------------------
            bool ackReceived = false;
            var timeoutAt = DateTime.UtcNow.AddSeconds(5);

            while (DateTime.UtcNow < timeoutAt)
            {
                bool m101 = await _pollingService.ReadBitAsync("M101");
                if (m101)
                {
                    ackReceived = true;
                    break;
                }
                await Task.Delay(100);
            }

            if (!ackReceived)
            {
                // 타임아웃 시 안전을 위해 M100 요청 비트를 다시 OFF로 복구
                await _pollingService.WriteBitAsync("M100", false);
                HandshakeStatusText = "[실패] PLC Ack(M101) 응답 타임아웃 (5초 초과)! M100을 OFF로 복구했습니다.";
                AddLog("[Handshake Timeout] 5초 이내에 M101(PLC Ack)이 ON되지 않아 M100을 OFF로 롤백했습니다.");
                return;
            }

            AddLog("[Handshake Step 3] PLC 응답 감지 성공! (M101 == ON 확인)");

            // -----------------------------------------------------------------
            // Step 4: M101 확인 완료 -> PC 요청 비트(M100) OFF 초기화
            // -----------------------------------------------------------------
            HandshakeStatusText = "[Step 4/4] M101(Ack) 수신 확인 -> M100(요청 비트) OFF 초기화 중...";
            await _pollingService.WriteBitAsync("M100", false);

            HandshakeStatusText = $"[완료] 작업지시 핸드셰이크 성공! (LOT: {WorkOrderLotId}, 설비 가동 시작)";
            AddLog("[Handshake Step 4] M100 = OFF(0) 초기화 완료. [PC <-> PLC 작업지시 핸드셰이크 시퀀스 정상 종료]");
            AddLog("==================================================================");
        }
        catch (Exception ex)
        {
            HandshakeStatusText = $"[오류] 핸드셰이크 중단: {ex.Message}";
            AddLog($"[Handshake Error] {ex.Message}");
        }
        finally
        {
            IsHandshakeRunning = false;
        }
    }

    [RelayCommand]
    private void ClearLogs()
    {
        CommunicationLogs.Clear();
    }

    // =========================================================================
    // 폴링 스냅샷 수신 및 UI 스레드 동기화 업데이트
    // =========================================================================

    private void OnPollUpdated(PlcPollSnapshot snapshot)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            HeartbeatM0 = snapshot.HeartbeatM0;
            LastPollTimeText = snapshot.Timestamp.ToString("HH:mm:ss.fff");

            // 1. M100 ~ M109 비트 상태 업데이트
            for (int i = 0; i < snapshot.MBits100To109.Length && i < MBitTags.Count; i++)
            {
                MBitTags[i].BitValue = snapshot.MBits100To109[i];
            }

            // 2. D200 ~ D219 워드 상태 및 멀티워드 해석값 업데이트
            var d = snapshot.DWords200To219;
            if (d.Length < 20)
                return;

            string lotString = PlcDataConverter.ToAscii(d.AsSpan(0, 5), 0, 5);
            short targetQty = d[5];
            float targetTemp = PlcDataConverter.ToFloat(d.AsSpan(6, 2), 0);
            float actualTemp = PlcDataConverter.ToFloat(d.AsSpan(8, 2), 0);
            short prodCount = d[10];
            int runTimeSec = PlcDataConverter.ToInt32(d.AsSpan(12, 2), 0);

            CurrentLotIdSummary = string.IsNullOrWhiteSpace(lotString) ? "(Empty)" : lotString;
            CurrentTargetQtySummary = targetQty;
            CurrentTargetTempSummary = targetTemp;
            CurrentActualTempSummary = actualTemp;
            CurrentProdCountSummary = prodCount;
            CurrentRunTimeSummary = runTimeSec;

            for (int i = 0; i < 20 && i < DWordTags.Count; i++)
            {
                DWordTags[i].WordValue = d[i];

                // 각 주소의 의미에 맞게 사용자가 직관적으로 이해할 수 있는 해석값(DisplayValue) 제공
                DWordTags[i].DisplayValue = i switch
                {
                    >= 0 and <= 4 => $"ASCII [{DWordTags[i].AsciiCharPreview}] (전체 LOT: \"{CurrentLotIdSummary}\")",
                    5 => $"{d[i]} EA (목표 수량)",
                    6 or 7 => $"Float 조합 = {targetTemp:F2} ℃",
                    8 or 9 => $"Float 조합 = {actualTemp:F2} ℃",
                    10 => $"{d[i]} EA (현재 생산 실적)",
                    11 => $"{d[i]} EA (양품 수량)",
                    12 or 13 => $"Int32 조합 = {runTimeSec} sec",
                    _ => $"{d[i]}"
                };
            }
        });
    }

    private void AddLog(string message)
    {
        string timestamped = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        if (Application.Current?.Dispatcher != null)
        {
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                CommunicationLogs.Insert(0, timestamped);
                if (CommunicationLogs.Count > 300)
                {
                    CommunicationLogs.RemoveAt(CommunicationLogs.Count - 1);
                }
            });
        }
    }

    private bool EnsureConnectedWithLog()
    {
        if (!IsConnected)
        {
            AddLog("[경고] PLC가 연결되어 있지 않습니다. 먼저 상단 [Connect] 버튼을 클릭하세요.");
            return false;
        }
        return true;
    }

    public void Dispose()
    {
        _pollingService.Dispose();
    }
}
