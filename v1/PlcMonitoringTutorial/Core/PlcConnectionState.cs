namespace PlcMonitoringTutorial.Core;

/// <summary>
/// PLC 통신 연결 상태를 나타내는 열거형입니다.
/// </summary>
public enum PlcConnectionState
{
    /// <summary>연결 해제됨</summary>
    Disconnected,

    /// <summary>연결 시도 중</summary>
    Connecting,

    /// <summary>정상 연결됨 (폴링 동작 중)</summary>
    Connected,

    /// <summary>통신 오류 발생</summary>
    Error
}
