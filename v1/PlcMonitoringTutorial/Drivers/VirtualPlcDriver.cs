using PlcMonitoringTutorial.Core;

namespace PlcMonitoringTutorial.Drivers;

/// <summary>
/// 실제 PLC 장비 없이 로컬 PC에서 즉시 테스트 및 학습할 수 있는 가상 시뮬레이터 드라이버입니다.
/// 
/// [내부 시뮬레이션 동작]
/// 1. Heartbeat 자동 토글: 연결 중 500ms 주기로 M0 비트를 ON/OFF 반전시킵니다.
/// 2. 작업지시 핸드셰이크(Handshake) 응답 시뮬레이션:
///    - PC가 M100(작업지시 요청 비트)을 ON(true)으로 켜면,
///    - 0.5초(500ms) 뒤 PLC가 데이터를 정상 수신했다는 의미로 M101(PLC 수신 확인 Ack 비트)을 ON으로 켜고,
///    - M102(설비 가동 중 상태 비트)를 ON으로 변경하며,
///    - D210(현재 생산 실적 카운트)을 주기적으로 증가시킵니다.
/// 3. PC가 M101 == true를 확인하고 M100을 OFF(false)로 내리면,
///    - 가상 PLC도 M101(Ack 비트)을 OFF로 내려서 표준 4-Step 핸드셰이크를 깔끔하게 마무리합니다.
/// </summary>
public sealed class VirtualPlcDriver : IPlcDriver
{
    private readonly object _syncRoot = new();
    private readonly bool[] _mMemory = new bool[10000];
    private readonly short[] _dMemory = new short[10000];

    private CancellationTokenSource? _simCts;
    private Task? _simLoopTask;
    private bool _handshakeInProgress;

    public string DriverName => "Virtual Simulator (Local Memory)";

    public bool IsConnected { get; private set; }

    public event Action<string>? LogMessage;

    public VirtualPlcDriver()
    {
        InitializeDefaultMemory();
    }

    /// <summary>
    /// 초기 실행 시 D 메모리와 M 메모리에 기본 샘플 데이터를 세팅합니다.
    /// </summary>
    private void InitializeDefaultMemory()
    {
        lock (_syncRoot)
        {
            // 초기 샘플 LOT 번호 ("READY_LOT") -> D200 ~ D204 (5 Words)
            short[] initLot = PlcDataConverter.FromAscii("READY_LOT", 5);
            Array.Copy(initLot, 0, _dMemory, 200, initLot.Length);

            // D205: 기본 목표 수량 = 500
            _dMemory[205] = 500;

            // D206~D207: 기본 설정 온도 (Float 125.5f)
            short[] initTargetTemp = PlcDataConverter.FromFloat(125.5f);
            _dMemory[206] = initTargetTemp[0];
            _dMemory[207] = initTargetTemp[1];

            // D208~D209: 현재 설비 온도 (Float 25.0f - 대기 상태)
            short[] initCurrTemp = PlcDataConverter.FromFloat(25.0f);
            _dMemory[208] = initCurrTemp[0];
            _dMemory[209] = initCurrTemp[1];

            // D210: 현재 생산 실적 수량 (Int16)
            _dMemory[210] = 0;

            // D211: 양품 수량 (Int16)
            _dMemory[211] = 0;

            // D212~D213: 누적 가동 시간(초) (Int32, 2 Words)
            short[] initRunTime = PlcDataConverter.FromInt32(0);
            _dMemory[212] = initRunTime[0];
            _dMemory[213] = initRunTime[1];

            // M103: 설비 자동 모드 (Auto Mode ON)
            _mMemory[103] = true;
        }
    }

    public async Task<bool> ConnectAsync(string ip, int port, CancellationToken ct = default)
    {
        await Task.Delay(150, ct); // 실제 소켓 연결 유사 체감 지연
        IsConnected = true;

        _simCts = new CancellationTokenSource();
        _simLoopTask = RunSimulationLoopAsync(_simCts.Token);

        LogMessage?.Invoke($"[VirtualPLC] 가상 시뮬레이터 연결 완료 (Target: {ip}:{port})");
        return true;
    }

    public async Task DisconnectAsync()
    {
        if (!IsConnected)
            return;

        IsConnected = false;
        if (_simCts != null)
        {
            await _simCts.CancelAsync();
            if (_simLoopTask != null)
            {
                try { await _simLoopTask; } catch (OperationCanceledException) { }
            }
            _simCts.Dispose();
            _simCts = null;
        }

        LogMessage?.Invoke("[VirtualPLC] 가상 시뮬레이터 연결이 해제되었습니다.");
    }

    public Task<bool> ReadBitAsync(string address, CancellationToken ct = default)
    {
        EnsureConnected();
        int index = ParseAddress(address, 'M');
        lock (_syncRoot)
        {
            return Task.FromResult(_mMemory[index]);
        }
    }

    public Task<bool[]> ReadBitsAsync(string startAddress, ushort count, CancellationToken ct = default)
    {
        EnsureConnected();
        int startIndex = ParseAddress(startAddress, 'M');
        bool[] result = new bool[count];

        lock (_syncRoot)
        {
            Array.Copy(_mMemory, startIndex, result, 0, count);
        }

        return Task.FromResult(result);
    }

    public Task WriteBitAsync(string address, bool value, CancellationToken ct = default)
    {
        EnsureConnected();
        int index = ParseAddress(address, 'M');

        lock (_syncRoot)
        {
            _mMemory[index] = value;
        }

        LogMessage?.Invoke($"[VirtualPLC][TX WriteBit] {address.ToUpperInvariant()} <= {(value ? "ON(1)" : "OFF(0)")}");

        // M100 (PC 작업지시 요청 트리거)이 ON으로 변경된 경우 0.5초 후 PLC 응답 시뮬레이션 실행
        if (index == 100 && value && !_handshakeInProgress)
        {
            _handshakeInProgress = true;
            _ = SimulateWorkOrderAckAsync();
        }
        // PC가 M101 Ack 확인 후 M100을 OFF로 내린 경우 -> 가상 PLC도 M101을 OFF로 리셋
        else if (index == 100 && !value)
        {
            _ = ResetAckBitAsync();
        }

        return Task.CompletedTask;
    }

    public Task<short[]> ReadWordsAsync(string startAddress, ushort count, CancellationToken ct = default)
    {
        EnsureConnected();
        int startIndex = ParseAddress(startAddress, 'D');
        short[] result = new short[count];

        lock (_syncRoot)
        {
            Array.Copy(_dMemory, startIndex, result, 0, count);
        }

        return Task.FromResult(result);
    }

    public Task WriteWordsAsync(string startAddress, short[] values, CancellationToken ct = default)
    {
        EnsureConnected();
        int startIndex = ParseAddress(startAddress, 'D');

        lock (_syncRoot)
        {
            Array.Copy(values, 0, _dMemory, startIndex, values.Length);
        }

        string hexPreview = string.Join(" ", values.Select(v => $"0x{(ushort)v:X4}"));
        LogMessage?.Invoke($"[VirtualPLC][TX WriteWords] {startAddress.ToUpperInvariant()} ({values.Length} Words) <= [{hexPreview}]");
        return Task.CompletedTask;
    }

    /// <summary>
    /// M100 == true 감지 시 0.5초 뒤 M101(PLC Ack) 및 M102(설비 가동 중)를 ON으로 변경하는 시뮬레이션
    /// </summary>
    private async Task SimulateWorkOrderAckAsync()
    {
        try
        {
            await Task.Delay(500);
            if (!IsConnected)
                return;

            string lotNo;
            short targetQty;
            float targetTemp;

            lock (_syncRoot)
            {
                // PC가 D200~D207에 기록한 작업지시 데이터 판독
                lotNo = PlcDataConverter.ToAscii(_dMemory.AsSpan(200, 5), 0, 5);
                targetQty = _dMemory[205];
                targetTemp = PlcDataConverter.ToFloat(_dMemory.AsSpan(206, 2), 0);

                // 신규 작업지시 시작이므로 생산 실적(D210, D211)을 0으로 초기화
                _dMemory[210] = 0;
                _dMemory[211] = 0;

                // M101(PLC 수신 확인 응답 Ack) ON, M102(설비 가동 중 상태) ON, M104(생산 완료 플래그) OFF
                _mMemory[101] = true;
                _mMemory[102] = true;
                _mMemory[104] = false;
            }

            LogMessage?.Invoke(
                $"[VirtualPLC][PLC 응답 시뮬레이션] 0.5초 경과 -> M101(PLC Ack)=ON, M102(설비 가동)=ON | 수신 지시: LOT='{lotNo}', 목표수량={targetQty}, 설정온도={targetTemp:F1}℃");
        }
        finally
        {
            _handshakeInProgress = false;
        }
    }

    /// <summary>
    /// PC가 핸드셰이크 완료 후 M100을 OFF하면, PLC도 0.2초 뒤 M101(Ack)을 OFF로 복귀시킵니다.
    /// </summary>
    private async Task ResetAckBitAsync()
    {
        await Task.Delay(200);
        lock (_syncRoot)
        {
            if (!_mMemory[100] && _mMemory[101])
            {
                _mMemory[101] = false;
                LogMessage?.Invoke("[VirtualPLC][Handshake] M100 OFF 확인 -> M101(PLC Ack) OFF 자동 복귀 완료");
            }
        }
    }

    /// <summary>
    /// 백그라운드 시뮬레이션 루프:
    /// - 500ms 주기로 M0(Heartbeat) 토글
    /// - M102(설비 가동 중)가 ON일 때 D210(생산 실적 카운트), D208~D209(현재 온도), D212~D213(누적 가동시간) 업데이트
    /// </summary>
    private async Task RunSimulationLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        int tickCount = 0;

        while (await timer.WaitForNextTickAsync(ct))
        {
            tickCount++;
            lock (_syncRoot)
            {
                // 1. Heartbeat (M0) 자동 반전
                _mMemory[0] = !_mMemory[0];

                // 2. M102(설비 가동 중)가 ON이고 M105(비상정지/알람)가 OFF일 때 생산 실적 시뮬레이션
                if (_mMemory[102] && !_mMemory[105])
                {
                    short targetQty = _dMemory[205];
                    short currentQty = _dMemory[210];

                    // 설정 온도(D206~D207)를 향해 현재 온도(D208~D209) 수렴 + 미세 노이즈
                    float targetTemp = PlcDataConverter.ToFloat(_dMemory.AsSpan(206, 2), 0);
                    float jitter = (float)Math.Sin(tickCount * 0.7) * 0.3f;
                    float simulatedTemp = targetTemp > 0 ? targetTemp + jitter : 25.0f;
                    short[] tempWords = PlcDataConverter.FromFloat(simulatedTemp);
                    _dMemory[208] = tempWords[0];
                    _dMemory[209] = tempWords[1];

                    // 생산 실적(D210) 및 양품 수량(D211) 증가
                    if (targetQty <= 0 || currentQty < targetQty)
                    {
                        _dMemory[210] = (short)(currentQty + 1);
                        _dMemory[211] = _dMemory[210];
                    }
                    else
                    {
                        // 목표 수량 도달 시 M104(목표 달성 완료 비트) ON, M102(가동 중) OFF
                        _mMemory[104] = true;
                        _mMemory[102] = false;
                        LogMessage?.Invoke($"[VirtualPLC] 목표 생산 수량({targetQty} EA) 도달 완료! (M104=ON, M102=OFF)");
                    }

                    // 1초(2틱)마다 누적 가동 시간(D212~D213, Int32) 1초 증가
                    if (tickCount % 2 == 0)
                    {
                        int runSeconds = PlcDataConverter.ToInt32(_dMemory.AsSpan(212, 2), 0) + 1;
                        short[] runWords = PlcDataConverter.FromInt32(runSeconds);
                        _dMemory[212] = runWords[0];
                        _dMemory[213] = runWords[1];
                    }
                }
            }
        }
    }

    private void EnsureConnected()
    {
        if (!IsConnected)
            throw new InvalidOperationException("가상 PLC 드라이버가 연결되어 있지 않습니다.");
    }

    private static int ParseAddress(string address, char expectedPrefix)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("주소가 비어 있습니다.", nameof(address));

        string trimmed = address.Trim().ToUpperInvariant();
        if (trimmed[0] != expectedPrefix || !int.TryParse(trimmed.AsSpan(1), out int number) || number < 0 || number >= 10000)
        {
            throw new ArgumentException($"유효하지 않은 {expectedPrefix} 메모리 주소입니다: {address} (허용 범위: {expectedPrefix}0 ~ {expectedPrefix}9999)");
        }

        return number;
    }

    public void Dispose()
    {
        _simCts?.Cancel();
        _simCts?.Dispose();
    }
}
