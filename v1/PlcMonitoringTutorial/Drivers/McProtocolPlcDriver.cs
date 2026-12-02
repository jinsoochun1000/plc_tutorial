using System.IO;
using System.Net.Sockets;
using PlcMonitoringTutorial.Core;

namespace PlcMonitoringTutorial.Drivers;

/// <summary>
/// 미쓰비시 MELSEC Q / L / iQ-R 시리즈 호환 **MC Protocol 3E Frame (Binary)** TCP/IP 소켓 드라이버입니다.
/// 
/// ========================================================================================================
/// [학습 가이드: MC Protocol 3E Frame Binary 요청(Request) 패킷 구조 (총 21 Bytes 헤더 + 쓰기 데이터)]
/// ========================================================================================================
/// Byte 00~01 : Subheader (서브헤더)             -> 요청 시 고정값 [0x50, 0x00] (응답 시 [0xD0, 0x00])
/// Byte 02    : Network No. (네트워크 번호)       -> 자국(Local) PLC 직접 연결 시 [0x00]
/// Byte 03    : PC No. (국번)                    -> 기본값 [0xFF] (자국 CPU)
/// Byte 04~05 : Request Dest. Module I/O No.     -> 기본값 [0xFF, 0x03] (0x03FF의 Little-Endian 표기)
/// Byte 06    : Request Dest. Module Station No. -> 기본값 [0x00]
/// Byte 07~08 : Request Data Length (데이터 길이) -> Byte 09(Monitoring Timer)부터 패킷 끝까지의 바이트 수 (Little-Endian)
///              (예: 읽기 요청은 Byte 09~20까지 항상 12바이트이므로 [0x0C, 0x00])
/// Byte 09~10 : CPU Monitoring Timer (감시 타이머)-> [0x10, 0x00] (0x0010 = 16 * 250ms = 4초 대기)
/// Byte 11~12 : Command (명령어)                 -> 일괄 읽기(Batch Read):  0x0401 -> [0x01, 0x04]
///                                               -> 일괄 쓰기(Batch Write): 0x1401 -> [0x01, 0x14]
/// Byte 13~14 : Subcommand (서브명령어)          -> Word 단위 명령: 0x0000 -> [0x00, 0x00]
///                                               -> Bit 단위 명령:  0x0001 -> [0x01, 0x00]
/// Byte 15~17 : Head Device Number (시작 주소)   -> 3바이트(24-bit) Little-Endian 정수
///                                                  (예: D200 -> 200(0x0000C8) -> [0xC8, 0x00, 0x00])
/// Byte 18    : Device Code (디바이스 코드)       -> M(내부 릴레이): 0x90, D(데이터 레지스터): 0xA8
/// Byte 19~20 : Number of Device Points (점수)   -> 읽거나 쓸 비트/워드 개수 (ushort, Little-Endian)
/// Byte 21~.. : Write Data (쓰기 명령일 때만 존재)
///              - Word 쓰기 시: 1 Word당 2바이트(Little-Endian)씩 연속 배치
///              - Bit 쓰기 시: 1바이트당 2개의 Bit를 상위 4비트(High Nibble)와 하위 4비트(Low Nibble)로 압축(Packing)
///                (예: 1번째 Bit ON, 2번째 Bit OFF -> 0x10, 홀수 개면 마지막 하위 4비트는 0으로 채움)
/// 
/// ========================================================================================================
/// [MC Protocol 3E Frame Binary 응답(Response) 패킷 구조 (최소 11 Bytes)]
/// ========================================================================================================
/// Byte 00~01 : Subheader (서브헤더)             -> [0xD0, 0x00]
/// Byte 02~06 : Access Route (네트워크~국번)     -> [0x00, 0xFF, 0xFF, 0x03, 0x00] (5 Bytes)
/// Byte 07~08 : Response Data Length             -> End Code(2 Bytes) + 읽은 데이터 바이트 수 (Little-Endian)
/// Byte 09~10 : End Code (종료 코드)             -> 정상 처리 시 0x0000 ([0x00, 0x00]), 에러 시 에러코드 반환
/// Byte 11~.. : Read Data (읽기 응답 데이터)
/// ========================================================================================================
/// </summary>
public sealed class McProtocolPlcDriver : IPlcDriver
{
    // MC Protocol 디바이스 코드 상수 (3E Binary 기준)
    private const byte DeviceCodeM = 0x90; // M 메모리 (내부 릴레이, 10진수 주소)
    private const byte DeviceCodeD = 0xA8; // D 메모리 (데이터 레지스터, 10진수 주소)

    // MC Protocol 명령어(Command) 및 서브명령어(Subcommand) 상수
    private const ushort CommandBatchRead = 0x0401;
    private const ushort CommandBatchWrite = 0x1401;
    private const ushort SubCommandWord = 0x0000;
    private const ushort SubCommandBit = 0x0001;

    private TcpClient? _tcpClient;
    private NetworkStream? _stream;

    public string DriverName => "Mitsubishi MC Protocol 3E (Binary)";

    public bool IsConnected => _tcpClient?.Connected == true && _stream != null;

    public event Action<string>? LogMessage;

    public async Task<bool> ConnectAsync(string ip, int port, CancellationToken ct = default)
    {
        await DisconnectAsync();

        try
        {
            _tcpClient = new TcpClient
            {
                NoDelay = true, // Nagle 알고리즘 비활성화 (실시간 제어 패킷 지연 최소화)
                ReceiveTimeout = 3000,
                SendTimeout = 3000
            };

            LogMessage?.Invoke($"[MC 3E] PLC TCP 소켓 연결 시도 중... ({ip}:{port})");
            await _tcpClient.ConnectAsync(ip, port, ct);
            _stream = _tcpClient.GetStream();

            LogMessage?.Invoke($"[MC 3E] PLC 연결 성공 ({ip}:{port})");
            return true;
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"[MC 3E][ERROR] 연결 실패: {ex.Message}");
            await DisconnectAsync();
            return false;
        }
    }

    public Task DisconnectAsync()
    {
        try
        {
            _stream?.Dispose();
            _tcpClient?.Close();
            _tcpClient?.Dispose();
        }
        catch
        {
            // 소켓 종료 중 예외 무시
        }
        finally
        {
            _stream = null;
            _tcpClient = null;
        }

        return Task.CompletedTask;
    }

    // =========================================================================
    // M 메모리 (Bit 영역 읽기/쓰기)
    // =========================================================================

    public async Task<bool> ReadBitAsync(string address, CancellationToken ct = default)
    {
        bool[] bits = await ReadBitsAsync(address, 1, ct);
        return bits[0];
    }

    public async Task<bool[]> ReadBitsAsync(string startAddress, ushort count, CancellationToken ct = default)
    {
        if (count == 0)
            return Array.Empty<bool>();

        int headAddress = ParseDeviceNumber(startAddress, 'M');

        // 1. 3E Binary Bit 일괄 읽기 요청 패킷 생성 (21 Bytes)
        byte[] requestPacket = Build3ERequestPacket(
            command: CommandBatchRead,
            subCommand: SubCommandBit,
            deviceCode: DeviceCodeM,
            headAddress: headAddress,
            pointCount: count,
            writePayload: ReadOnlySpan<byte>.Empty);

        // 2. 패킷 송신 및 응답 데이터(EndCode 이후의 순수 데이터부) 수신
        // 폴링 중 과도한 로그 출력을 방지하기 위해 단일 제어/소량 읽기 또는 에러 시 상세 기록
        byte[] responseData = await SendAndReceiveAsync(requestPacket, logTraffic: count == 1, $"ReadBits({startAddress}, {count})", ct);

        // 3. Bit 응답 파싱:
        // MC Protocol 3E Binary에서 Bit 단위로 읽거나 쓸 때는 1 Byte 안에 2개의 Bit가 Nibble(4비트) 단위로 들어옵니다.
        // - 상위 4비트(0x10): 짝수 인덱스(0, 2, 4...) 번째 Bit 상태 (0x10이면 ON, 0x00이면 OFF)
        // - 하위 4비트(0x01): 홀수 인덱스(1, 3, 5...) 번째 Bit 상태 (0x01이면 ON, 0x00이면 OFF)
        int expectedByteLength = (count + 1) / 2;
        if (responseData.Length < expectedByteLength)
            throw new InvalidDataException($"MC Protocol Bit 응답 데이터 길이가 부족합니다. (예상: {expectedByteLength}B, 실제: {responseData.Length}B)");

        bool[] result = new bool[count];
        for (int i = 0; i < count; i++)
        {
            byte packedByte = responseData[i / 2];
            if (i % 2 == 0)
            {
                // 첫 번째(짝수 인덱스) 비트는 상위 4비트(High Nibble: 0x10) 확인
                result[i] = (packedByte & 0x10) != 0;
            }
            else
            {
                // 두 번째(홀수 인덱스) 비트는 하위 4비트(Low Nibble: 0x01) 확인
                result[i] = (packedByte & 0x01) != 0;
            }
        }

        return result;
    }

    public async Task WriteBitAsync(string address, bool value, CancellationToken ct = default)
    {
        int headAddress = ParseDeviceNumber(address, 'M');

        // Bit 1개 쓰기 시 1바이트 Payload: ON이면 상위 니블에 1(0x10), OFF이면 0(0x00)
        byte[] writePayload = new byte[] { value ? (byte)0x10 : (byte)0x00 };

        byte[] requestPacket = Build3ERequestPacket(
            command: CommandBatchWrite,
            subCommand: SubCommandBit,
            deviceCode: DeviceCodeM,
            headAddress: headAddress,
            pointCount: 1,
            writePayload: writePayload);

        await SendAndReceiveAsync(requestPacket, logTraffic: true, $"WriteBit({address} <= {(value ? "ON" : "OFF")})", ct);
    }

    // =========================================================================
    // D 메모리 (Word 영역 읽기/쓰기)
    // =========================================================================

    public async Task<short[]> ReadWordsAsync(string startAddress, ushort count, CancellationToken ct = default)
    {
        if (count == 0)
            return Array.Empty<short>();

        int headAddress = ParseDeviceNumber(startAddress, 'D');

        // 1. 3E Binary Word 일괄 읽기 요청 패킷 조립 (21 Bytes)
        byte[] requestPacket = Build3ERequestPacket(
            command: CommandBatchRead,
            subCommand: SubCommandWord,
            deviceCode: DeviceCodeD,
            headAddress: headAddress,
            pointCount: count,
            writePayload: ReadOnlySpan<byte>.Empty);

        // 2. 패킷 송신 및 응답 수신 (1 Word = 2 Bytes)
        byte[] responseData = await SendAndReceiveAsync(requestPacket, logTraffic: false, $"ReadWords({startAddress}, {count})", ct);

        int expectedBytes = count * 2;
        if (responseData.Length < expectedBytes)
            throw new InvalidDataException($"MC Protocol Word 응답 데이터 길이가 부족합니다. (예상: {expectedBytes}B, 실제: {responseData.Length}B)");

        // 3. Little-Endian 바이트 배열을 short[] 배열로 변환
        short[] words = new short[count];
        for (int i = 0; i < count; i++)
        {
            byte lowByte = responseData[i * 2];
            byte highByte = responseData[(i * 2) + 1];
            words[i] = (short)(lowByte | (highByte << 8));
        }

        return words;
    }

    public async Task WriteWordsAsync(string startAddress, short[] values, CancellationToken ct = default)
    {
        if (values == null || values.Length == 0)
            return;

        int headAddress = ParseDeviceNumber(startAddress, 'D');

        // 1. short[] 배열을 Little-Endian 바이트 배열(1 Word = 2 Bytes)로 직렬화
        byte[] writePayload = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            ushort word = (ushort)values[i];
            writePayload[i * 2] = (byte)(word & 0xFF);              // Low Byte
            writePayload[(i * 2) + 1] = (byte)((word >> 8) & 0xFF); // High Byte
        }

        // 2. 3E Binary Word 일괄 쓰기 요청 패킷 조립 (21 Bytes 헤더 + N*2 Bytes 데이터)
        byte[] requestPacket = Build3ERequestPacket(
            command: CommandBatchWrite,
            subCommand: SubCommandWord,
            deviceCode: DeviceCodeD,
            headAddress: headAddress,
            pointCount: (ushort)values.Length,
            writePayload: writePayload);

        // 3. 송수신 및 EndCode 검증 (Write 패킷은 항상 Hex 로그 출력)
        await SendAndReceiveAsync(requestPacket, logTraffic: true, $"WriteWords({startAddress}, {values.Length} Words)", ct);
    }

    // =========================================================================
    // 핵심 학습 포인트: 3E Frame Binary 패킷 빌더 및 소켓 송수신 파서
    // =========================================================================

    /// <summary>
    /// 미쓰비시 MC Protocol 3E Frame (Binary) 표준 요청 패킷을 조립합니다.
    /// </summary>
    private static byte[] Build3ERequestPacket(
        ushort command,
        ushort subCommand,
        byte deviceCode,
        int headAddress,
        ushort pointCount,
        ReadOnlySpan<byte> writePayload)
    {
        // Byte 09(Monitoring Timer)부터 끝까지의 데이터 길이 = 기본 12바이트 + 쓰기 데이터 바이트 수
        ushort requestDataLength = (ushort)(12 + writePayload.Length);

        byte[] packet = new byte[21 + writePayload.Length];

        // [0~1] Subheader: 3E Frame Binary 요청은 항상 0x50, 0x00
        packet[0] = 0x50;
        packet[1] = 0x00;

        // [2] Network No.: 0x00 (자국)
        packet[2] = 0x00;

        // [3] PC No.: 0xFF (자국 PLC CPU)
        packet[3] = 0xFF;

        // [4~5] Request Destination Module I/O No.: 0x03FF (Little-Endian -> 0xFF, 0x03)
        packet[4] = 0xFF;
        packet[5] = 0x03;

        // [6] Request Destination Module Station No.: 0x00
        packet[6] = 0x00;

        // [7~8] Request Data Length (Little-Endian)
        packet[7] = (byte)(requestDataLength & 0xFF);
        packet[8] = (byte)((requestDataLength >> 8) & 0xFF);

        // [9~10] CPU Monitoring Timer: 0x0010 (16 * 250ms = 4초, Little-Endian -> 0x10, 0x00)
        packet[9] = 0x10;
        packet[10] = 0x00;

        // [11~12] Command: Read(0x0401 -> 0x01, 0x04) / Write(0x1401 -> 0x01, 0x14)
        packet[11] = (byte)(command & 0xFF);
        packet[12] = (byte)((command >> 8) & 0xFF);

        // [13~14] Subcommand: Word(0x0000 -> 0x00, 0x00) / Bit(0x0001 -> 0x01, 0x00)
        packet[13] = (byte)(subCommand & 0xFF);
        packet[14] = (byte)((subCommand >> 8) & 0xFF);

        // [15~17] Head Device Number: 3바이트(24-bit) Little-Endian 주소
        packet[15] = (byte)(headAddress & 0xFF);
        packet[16] = (byte)((headAddress >> 8) & 0xFF);
        packet[17] = (byte)((headAddress >> 16) & 0xFF);

        // [18] Device Code: M(0x90) 또는 D(0xA8)
        packet[18] = deviceCode;

        // [19~20] Number of Device Points (Little-Endian)
        packet[19] = (byte)(pointCount & 0xFF);
        packet[20] = (byte)((pointCount >> 8) & 0xFF);

        // [21~..] Write Data 복사 (쓰기 명령인 경우)
        if (!writePayload.IsEmpty)
        {
            writePayload.CopyTo(packet.AsSpan(21));
        }

        return packet;
    }

    /// <summary>
    /// TCP 스트림으로 요청 패킷을 전송하고, 3E Binary 응답 헤더(11바이트) 및 페이로드를 정확히 읽어 파싱합니다.
    /// </summary>
    private async Task<byte[]> SendAndReceiveAsync(
        byte[] requestPacket,
        bool logTraffic,
        string operationName,
        CancellationToken ct)
    {
        if (_stream == null || !IsConnected)
            throw new InvalidOperationException("PLC TCP 소켓이 연결되어 있지 않습니다.");

        if (logTraffic)
        {
            LogMessage?.Invoke($"[MC 3E][TX] {operationName} -> {BitConverter.ToString(requestPacket).Replace("-", " ")}");
        }

        // 1. 요청 패킷 전체 전송
        await _stream.WriteAsync(requestPacket, ct);

        // 2. 3E Frame Binary 응답 헤더는 먼저 9바이트(Subheader 2B + Access Route 5B + DataLength 2B)를 읽음
        byte[] headerBuffer = new byte[9];
        await ReadExactBytesAsync(_stream, headerBuffer, ct);

        // Subheader 검증 (3E Binary 응답은 항상 0xD0, 0x00)
        if (headerBuffer[0] != 0xD0 || headerBuffer[1] != 0x00)
        {
            throw new InvalidDataException(
                $"비정상 MC 3E 응답 서브헤더 수신: 0x{headerBuffer[0]:X2} 0x{headerBuffer[1]:X2} (예상: 0xD0 0x00)");
        }

        // Byte 7~8: 이후 이어질 바이트 길이 (End Code 2바이트 + Read Data N바이트)
        ushort remainingLength = (ushort)(headerBuffer[7] | (headerBuffer[8] << 8));
        if (remainingLength < 2)
        {
            throw new InvalidDataException($"비정상 MC 3E 응답 데이터 길이: {remainingLength}");
        }

        // 3. 남은 바이트(End Code 2B + 응답 데이터)를 정확히 읽음
        byte[] bodyBuffer = new byte[remainingLength];
        await ReadExactBytesAsync(_stream, bodyBuffer, ct);

        if (logTraffic)
        {
            byte[] fullResponse = new byte[headerBuffer.Length + bodyBuffer.Length];
            Buffer.BlockCopy(headerBuffer, 0, fullResponse, 0, headerBuffer.Length);
            Buffer.BlockCopy(bodyBuffer, 0, fullResponse, headerBuffer.Length, bodyBuffer.Length);
            LogMessage?.Invoke($"[MC 3E][RX] {operationName} <- {BitConverter.ToString(fullResponse).Replace("-", " ")}");
        }

        // 4. End Code (종료 코드, bodyBuffer[0~1]) 확인 (0x0000이면 정상)
        ushort endCode = (ushort)(bodyBuffer[0] | (bodyBuffer[1] << 8));
        if (endCode != 0x0000)
        {
            throw new InvalidOperationException(
                $"PLC MC Protocol 에러 응답 수신! Operation={operationName}, EndCode=0x{endCode:X4}");
        }

        // 5. End Code(2바이트)를 제외한 순수 Read Data 반환
        int dataLength = remainingLength - 2;
        if (dataLength == 0)
            return Array.Empty<byte>();

        byte[] readData = new byte[dataLength];
        Buffer.BlockCopy(bodyBuffer, 2, readData, 0, dataLength);
        return readData;
    }

    /// <summary>
    /// TCP 스트림 특성상 패킷이 분할(Fragmentation) 수신될 수 있으므로,
    /// 요청한 바이트 수만큼 모두 도착할 때까지 반복해서 읽는 헬퍼 메서드입니다.
    /// </summary>
    private static async Task ReadExactBytesAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int bytesRead = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct);
            if (bytesRead == 0)
            {
                throw new EndOfStreamException("PLC 원격 호스트에 의해 TCP 연결이 종료되었습니다.");
            }
            totalRead += bytesRead;
        }
    }

    private static int ParseDeviceNumber(string address, char expectedPrefix)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("PLC 주소가 비어 있습니다.", nameof(address));

        string trimmed = address.Trim().ToUpperInvariant();
        if (trimmed[0] != expectedPrefix || !int.TryParse(trimmed.AsSpan(1), out int deviceNumber) || deviceNumber < 0)
        {
            throw new ArgumentException($"유효하지 않은 {expectedPrefix} 디바이스 주소입니다: {address}");
        }

        return deviceNumber;
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _tcpClient?.Dispose();
    }
}
