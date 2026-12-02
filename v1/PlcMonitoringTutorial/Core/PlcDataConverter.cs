using System.Text;

namespace PlcMonitoringTutorial.Core;

/// <summary>
/// PLC D 메모리(16-bit Word 레지스터)와 C# 데이터 타입 간의 변환을 담당하는 정적 헬퍼 클래스입니다.
/// 
/// [핵심 학습 포인트: PLC Word 메모리 구조와 Endianness]
/// 1. 미쓰비시 MELSEC PLC의 D 레지스터 1개(1 Word)는 16비트(2바이트 = Low Byte + High Byte) 크기입니다.
/// 2. 16비트를 초과하는 데이터(32-bit Int32, 32-bit Float, 긴 문자열 등)는 연속된 여러 개의 D 레지스터에 나누어 저장합니다.
///    - 예: D206~D207 (2 Words = 4 Bytes)에 32-bit Float(단정밀도 실수) 1개를 저장합니다.
/// 3. 미쓰비시 PLC(MC Protocol)는 기본적으로 Little-Endian(하위 워드/하위 바이트 우선) 방식을 사용합니다.
///    - 하위 워드(Low Word)가 앞쪽 주소(예: D206)에 저장되고,
///    - 상위 워드(High Word)가 뒤쪽 주소(예: D207)에 저장됩니다.
/// </summary>
public static class PlcDataConverter
{
    // =========================================================================
    // 1. 1 Word (16-bit) <-> short / ushort 변환
    // =========================================================================

    /// <summary>
    /// 16-bit 부호 있는 정수(short)를 단일 Word 배열로 변환합니다.
    /// </summary>
    public static short[] FromInt16(short value) => new[] { value };

    /// <summary>
    /// Word 배열의 지정된 오프셋에서 16-bit 부호 있는 정수(short)를 읽어옵니다.
    /// </summary>
    public static short ToInt16(ReadOnlySpan<short> words, int offset = 0)
    {
        if (words.Length < offset + 1)
            throw new ArgumentOutOfRangeException(nameof(offset), "1 Word(Int16)를 읽기 위한 배열 길이가 부족합니다.");

        return words[offset];
    }

    /// <summary>
    /// Word 배열의 지정된 오프셋에서 16-bit 부호 없는 정수(ushort)를 읽어옵니다.
    /// </summary>
    public static ushort ToUInt16(ReadOnlySpan<short> words, int offset = 0)
    {
        return (ushort)ToInt16(words, offset);
    }

    // =========================================================================
    // 2. 2 Words (32-bit) <-> int (DInt, Little-Endian 기준) 변환
    // =========================================================================

    /// <summary>
    /// 32-bit 정수(int)를 2개의 16-bit Word 배열로 분할(Word Split)합니다. (Little-Endian 기준)
    /// 
    /// [메모리 배치 예시: 값 0x12345678 (305,419,896)]
    /// - words[0] (예: D200, Low Word)  = 0x5678
    /// - words[1] (예: D201, High Word) = 0x1234
    /// </summary>
    public static short[] FromInt32(int value)
    {
        // 하위 16비트(Low Word)를 첫 번째 레지스터에, 상위 16비트(High Word)를 두 번째 레지스터에 배치
        short lowWord = (short)(value & 0xFFFF);
        short highWord = (short)((value >> 16) & 0xFFFF);
        return new[] { lowWord, highWord };
    }

    /// <summary>
    /// 연속된 2개의 16-bit Word(Low Word + High Word)를 조합하여 32-bit 정수(int)로 변환합니다.
    /// </summary>
    public static int ToInt32(ReadOnlySpan<short> words, int offset = 0)
    {
        if (words.Length < offset + 2)
            throw new ArgumentOutOfRangeException(nameof(offset), "2 Words(Int32)를 읽기 위한 배열 길이가 부족합니다.");

        // 하위 워드에서 부호 확장(Sign Extension)이 일어나지 않도록 ushort(0xFFFF)로 마스킹한 뒤 결합
        int low = (ushort)words[offset];
        int high = (ushort)words[offset + 1];
        return low | (high << 16);
    }

    // =========================================================================
    // 3. 2 Words (32-bit) <-> float (IEEE 754 Real, Little-Endian 기준) 변환
    // =========================================================================

    /// <summary>
    /// 32-bit 부동소수점 실수(float)를 2개의 16-bit Word 배열로 분할합니다.
    /// 
    /// [동작 원리]
    /// 1. IEEE 754 단정밀도 실수(float, 4바이트)를 Little-Endian 4바이트 배열 [B0, B1, B2, B3]로 추출합니다.
    /// 2. 앞의 2바이트[B0, B1]를 묶어 Low Word(예: D206)로 만들고,
    ///    뒤의 2바이트[B2, B3]를 묶어 High Word(예: D207)로 만듭니다.
    /// 
    /// 예: 125.5f -> IEEE 754 Hex: 0x42FB0000 -> 바이트 [0x00, 0x00, 0xFB, 0x42]
    ///    -> words[0] (D206) = 0x0000 (0)
    ///    -> words[1] (D207) = 0x42FB (17147)
    /// </summary>
    public static short[] FromFloat(float value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BitConverter.TryWriteBytes(bytes, value);

        // x86/x64 Windows 환경은 기본적으로 Little-Endian이지만, 플랫폼 독립성을 위해 명시적으로 보정
        if (!BitConverter.IsLittleEndian)
        {
            bytes.Reverse();
        }

        short lowWord = (short)(bytes[0] | (bytes[1] << 8));
        short highWord = (short)(bytes[2] | (bytes[3] << 8));
        return new[] { lowWord, highWord };
    }

    /// <summary>
    /// 연속된 2개의 16-bit Word를 IEEE 754 32-bit 실수(float)로 변환합니다.
    /// </summary>
    public static float ToFloat(ReadOnlySpan<short> words, int offset = 0)
    {
        if (words.Length < offset + 2)
            throw new ArgumentOutOfRangeException(nameof(offset), "2 Words(Float)를 읽기 위한 배열 길이가 부족합니다.");

        Span<byte> bytes = stackalloc byte[4];
        ushort lowWord = (ushort)words[offset];
        ushort highWord = (ushort)words[offset + 1];

        bytes[0] = (byte)(lowWord & 0xFF);
        bytes[1] = (byte)((lowWord >> 8) & 0xFF);
        bytes[2] = (byte)(highWord & 0xFF);
        bytes[3] = (byte)((highWord >> 8) & 0xFF);

        if (!BitConverter.IsLittleEndian)
        {
            bytes.Reverse();
        }

        return BitConverter.ToSingle(bytes);
    }

    // =========================================================================
    // 4. N Words <-> ASCII 문자열 (1 Word = 영문/숫자 2글자) 변환
    // =========================================================================

    /// <summary>
    /// ASCII 문자열을 지정된 워드 수(wordCount)만큼의 16-bit Word 배열로 변환합니다.
    /// 
    /// [메모리 배치 원리]
    /// - 1 Word(16비트 = 2바이트)에는 ASCII 문자 2개(각 1바이트)가 들어갑니다.
    /// - 따라서 10자리 LOT 번호(예: "WO261101A")를 저장하려면 5 Words(예: D200~D204)가 필요합니다.
    /// - 각 Word의 하위 바이트(Low Byte)에 첫 번째 문자가, 상위 바이트(High Byte)에 두 번째 문자가 저장됩니다.
    /// - 문자열 길이가 (wordCount * 2)보다 짧으면 남는 공간은 NULL(0x00)로 패딩하여 이전 잔여 데이터를 지웁니다.
    /// 
    /// [예시: "WO261101A" (9글자, 5 Words)]
    /// - D200: Low='W'(0x57), High='O'(0x4F) -> 0x4F57
    /// - D201: Low='2'(0x32), High='6'(0x36) -> 0x3632
    /// - D202: Low='1'(0x31), High='1'(0x31) -> 0x3131
    /// - D203: Low='0'(0x30), High='1'(0x31) -> 0x3130
    /// - D204: Low='A'(0x41), High='\0'(0x00) -> 0x0041
    /// </summary>
    public static short[] FromAscii(string text, int wordCount)
    {
        if (wordCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(wordCount), "워드 수는 1 이상이어야 합니다.");

        short[] result = new short[wordCount];
        if (string.IsNullOrEmpty(text))
            return result;

        byte[] asciiBytes = Encoding.ASCII.GetBytes(text);
        int maxBytes = wordCount * 2;
        int copyLength = Math.Min(asciiBytes.Length, maxBytes);

        for (int i = 0; i < copyLength; i++)
        {
            int wordIndex = i / 2;
            bool isHighByte = (i % 2) == 1;

            if (!isHighByte)
            {
                // 짝수 인덱스(0, 2, 4...): 해당 워드의 하위 바이트(Low Byte)에 기록
                result[wordIndex] = asciiBytes[i];
            }
            else
            {
                // 홀수 인덱스(1, 3, 5...): 해당 워드의 상위 바이트(High Byte)에 OR 연산으로 결합
                result[wordIndex] = (short)((ushort)result[wordIndex] | (asciiBytes[i] << 8));
            }
        }

        return result;
    }

    /// <summary>
    /// 연속된 N개의 16-bit Word 배열에서 ASCII 문자열을 추출합니다.
    /// NULL 문자(0x00)를 만나면 문자열의 끝으로 간주하고 앞뒤 공백을 제거합니다.
    /// </summary>
    public static string ToAscii(ReadOnlySpan<short> words, int offset, int wordCount)
    {
        if (words.Length < offset + wordCount)
            throw new ArgumentOutOfRangeException(nameof(offset), "ASCII 문자열을 읽기 위한 배열 길이가 부족합니다.");

        byte[] bytes = new byte[wordCount * 2];
        int validByteCount = 0;

        for (int i = 0; i < wordCount; i++)
        {
            ushort word = (ushort)words[offset + i];
            byte lowByte = (byte)(word & 0xFF);
            byte highByte = (byte)((word >> 8) & 0xFF);

            if (lowByte == 0x00)
                break;
            bytes[validByteCount++] = lowByte;

            if (highByte == 0x00)
                break;
            bytes[validByteCount++] = highByte;
        }

        return Encoding.ASCII.GetString(bytes, 0, validByteCount).TrimEnd();
    }
}
