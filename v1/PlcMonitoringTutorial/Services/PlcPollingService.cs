using PlcMonitoringTutorial.Core;

namespace PlcMonitoringTutorial.Services;

/// <summary>
/// 폴링 주기마다 PLC에서 일괄 읽어온 스냅샷 데이터입니다.
/// </summary>
public sealed record PlcPollSnapshot(
    bool HeartbeatM0,
    bool[] MBits100To109,
    short[] DWords200To219,
    DateTime Timestamp);

/// <summary>
/// PeriodicTimer와 SemaphoreSlim(1, 1)을 활용한 비동기 고속 PLC 폴링 및 통신 동기화 서비스입니다.
/// 
/// [핵심 설계 포인트: 스레드 안전성(Concurrency)]
/// - PLC TCP/IP 소켓 통신(MC Protocol 등)은 한 번에 하나의 요청(Request)을 보내고 응답(Response)을 받아야 합니다.
/// - 백그라운드 폴링 루프(Read)가 돌고 있는 도중 사용자가 UI에서 [Write] 또는 [작업지시 전송] 버튼을 누르면,
///   두 스레드가 동시에 하나의 NetworkStream에 접근하여 패킷이 뒤섞이는(Packet Corruption) 치명적인 문제가 발생할 수 있습니다.
/// - 이를 완벽히 방지하기 위해 모든 드라이버 I/O 호출을 `SemaphoreSlim(1, 1)` 내부에서 직렬화하여 실행합니다.
/// </summary>
public sealed class PlcPollingService : IDisposable
{
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private IPlcDriver? _driver;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private int _pollingIntervalMs = 200;

    /// <summary>현재 활성화된 PLC 드라이버</summary>
    public IPlcDriver? CurrentDriver => _driver;

    /// <summary>폴링 데이터 수신 시 발생하는 이벤트</summary>
    public event Action<PlcPollSnapshot>? PollUpdated;

    /// <summary>통신 에러 또는 상태 로그 발생 시 전달하는 이벤트</summary>
    public event Action<string>? LogMessage;

    /// <summary>
    /// 폴링 주기를 동적으로 변경합니다 (허용 범위: 100ms ~ 2000ms).
    /// </summary>
    public int PollingIntervalMs
    {
        get => _pollingIntervalMs;
        set => _pollingIntervalMs = Math.Clamp(value, 100, 2000);
    }

    /// <summary>
    /// 지정된 드라이버로 PLC에 연결하고 백그라운드 PeriodicTimer 폴링을 시작합니다.
    /// </summary>
    public async Task<bool> ConnectAndStartAsync(
        IPlcDriver driver,
        string ip,
        int port,
        int intervalMs,
        CancellationToken ct = default)
    {
        await StopAndDisconnectAsync();

        PollingIntervalMs = intervalMs;
        _driver = driver;
        _driver.LogMessage += OnDriverLogMessage;

        bool connected;
        await _ioLock.WaitAsync(ct);
        try
        {
            connected = await _driver.ConnectAsync(ip, port, ct);
        }
        finally
        {
            _ioLock.Release();
        }

        if (!connected)
        {
            _driver.LogMessage -= OnDriverLogMessage;
            _driver = null;
            return false;
        }

        _pollCts = new CancellationTokenSource();
        _pollTask = RunPollingLoopAsync(_pollCts.Token);
        return true;
    }

    /// <summary>
    /// 백그라운드 폴링을 중지하고 PLC 연결을 안전하게 해제합니다.
    /// </summary>
    public async Task StopAndDisconnectAsync()
    {
        if (_pollCts != null)
        {
            await _pollCts.CancelAsync();
            if (_pollTask != null)
            {
                try
                {
                    await _pollTask;
                }
                catch (OperationCanceledException)
                {
                    // 정상 취소
                }
            }
            _pollCts.Dispose();
            _pollCts = null;
            _pollTask = null;
        }

        if (_driver != null)
        {
            await _ioLock.WaitAsync();
            try
            {
                await _driver.DisconnectAsync();
                _driver.LogMessage -= OnDriverLogMessage;
                _driver.Dispose();
                _driver = null;
            }
            finally
            {
                _ioLock.Release();
            }
        }
    }

    // =========================================================================
    // 스레드 안전(SemaphoreSlim) 읽기/쓰기 래퍼 메서드
    // =========================================================================

    public async Task<bool> ReadBitAsync(string address, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDriverReady();
            return await _driver!.ReadBitAsync(address, ct);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteBitAsync(string address, bool value, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDriverReady();
            await _driver!.WriteBitAsync(address, value, ct);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<short[]> ReadWordsAsync(string startAddress, ushort count, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDriverReady();
            return await _driver!.ReadWordsAsync(startAddress, count, ct);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteWordsAsync(string startAddress, short[] values, CancellationToken ct = default)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            EnsureDriverReady();
            await _driver!.WriteWordsAsync(startAddress, values, ct);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    // =========================================================================
    // PeriodicTimer 기반 고속 블록 폴링 루프
    // =========================================================================

    private async Task RunPollingLoopAsync(CancellationToken ct)
    {
        int currentInterval = _pollingIntervalMs;
        PeriodicTimer timer = new(TimeSpan.FromMilliseconds(currentInterval));

        try
        {
            // 연결 직후 첫 1회 즉시 스캔 수행 후 타이머 대기 진입
            do
            {
                // 사용자가 UI에서 폴링 주기를 변경한 경우 즉시 타이머 재생성 반영
                if (currentInterval != _pollingIntervalMs)
                {
                    currentInterval = _pollingIntervalMs;
                    timer.Dispose();
                    timer = new PeriodicTimer(TimeSpan.FromMilliseconds(currentInterval));
                }

                await PollOnceAsync(ct);
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            // 폴링 정상 종료
        }
        finally
        {
            timer.Dispose();
        }
    }

    private async Task PollOnceAsync(CancellationToken ct)
    {
        await _ioLock.WaitAsync(ct);
        try
        {
            if (_driver == null || !_driver.IsConnected)
                return;

            // 1. Heartbeat M0 읽기
            bool m0 = await _driver.ReadBitAsync("M0", ct);

            // 2. M100 ~ M109 연속 10개 비트 블록 일괄 읽기
            bool[] mBits = await _driver.ReadBitsAsync("M100", 10, ct);

            // 3. D200 ~ D219 연속 20개 워드 블록 일괄 읽기
            short[] dWords = await _driver.ReadWordsAsync("D200", 20, ct);

            var snapshot = new PlcPollSnapshot(m0, mBits, dWords, DateTime.Now);
            PollUpdated?.Invoke(snapshot);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[Polling Error] {ex.Message}");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private void OnDriverLogMessage(string message)
    {
        LogMessage?.Invoke(message);
    }

    private void EnsureDriverReady()
    {
        if (_driver == null || !_driver.IsConnected)
            throw new InvalidOperationException("PLC가 연결되어 있지 않습니다. 먼저 [Connect]를 수행하십시오.");
    }

    public void Dispose()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _driver?.Dispose();
        _ioLock.Dispose();
    }
}
