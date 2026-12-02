namespace PlcMonitoringTutorial.Core;

/// <summary>
/// PLC 통신 추상화 인터페이스입니다.
/// 가상 시뮬레이터(VirtualPlcDriver)와 실제 미쓰비시 MC Protocol(McProtocolPlcDriver)을
/// 동일한 인터페이스로 교체(Toggle)하여 사용할 수 있도록 설계되었습니다.
/// </summary>
public interface IPlcDriver : IDisposable
{
    /// <summary>드라이버 표시 이름</summary>
    string DriverName { get; }

    /// <summary>현재 연결 여부</summary>
    bool IsConnected { get; }

    /// <summary>
    /// 드라이버 내부에서 발생하는 송수신 패킷(TX/RX) 또는 시뮬레이션 이벤트를 UI 로그로 전달하는 이벤트입니다.
    /// </summary>
    event Action<string>? LogMessage;

    /// <summary>
    /// 지정된 IP와 Port로 PLC에 비동기 연결합니다.
    /// </summary>
    Task<bool> ConnectAsync(string ip, int port, CancellationToken ct = default);

    /// <summary>
    /// PLC 연결을 해제합니다.
    /// </summary>
    Task DisconnectAsync();

    // =========================================================================
    // M 메모리 (Bit 영역 - 릴레이/플래그 제어)
    // =========================================================================

    /// <summary>
    /// 단일 M 비트 주소를 읽어옵니다. (예: "M100")
    /// </summary>
    Task<bool> ReadBitAsync(string address, CancellationToken ct = default);

    /// <summary>
    /// 시작 주소부터 연속된 M 비트 블록을 읽어옵니다. (예: "M100"부터 10개)
    /// </summary>
    Task<bool[]> ReadBitsAsync(string startAddress, ushort count, CancellationToken ct = default);

    /// <summary>
    /// 단일 M 비트 주소에 ON(true) 또는 OFF(false) 값을 씁니다.
    /// </summary>
    Task WriteBitAsync(string address, bool value, CancellationToken ct = default);

    // =========================================================================
    // D 메모리 (Word 영역 - 16bit 레지스터 데이터 읽기/쓰기)
    // =========================================================================

    /// <summary>
    /// 시작 주소부터 연속된 D 워드(16-bit) 블록을 읽어옵니다. (예: "D200"부터 20워드)
    /// </summary>
    Task<short[]> ReadWordsAsync(string startAddress, ushort count, CancellationToken ct = default);

    /// <summary>
    /// 시작 주소부터 연속된 D 워드(16-bit) 블록에 값을 씁니다.
    /// </summary>
    Task WriteWordsAsync(string startAddress, short[] values, CancellationToken ct = default);
}
