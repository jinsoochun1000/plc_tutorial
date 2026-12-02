using CommunityToolkit.Mvvm.ComponentModel;

namespace PlcMonitoringTutorial.Core;

/// <summary>
/// PLC 데이터 해석 타입을 정의합니다.
/// </summary>
public enum PlcDataType
{
    Bit,
    Int16,
    Int32,
    Float,
    Ascii
}

/// <summary>
/// PLC 메모리(M 비트 또는 D 워드) 개별 태그의 실시간 상태와 메타데이터를 담는 모델입니다.
/// WPF UI 바인딩을 위해 ObservableObject를 상속받습니다.
/// </summary>
public partial class PlcTag : ObservableObject
{
    /// <summary>메모리 주소 (예: "M100", "D200")</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>데이터 타입 (Bit, Int16, Int32, Float, Ascii)</summary>
    [ObservableProperty]
    private PlcDataType _dataType;

    /// <summary>태그 명칭 및 용도 설명</summary>
    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>M 메모리(Bit) 현재 상태 (true: ON, false: OFF)</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BitStateText))]
    private bool _bitValue;

    /// <summary>D 메모리(Word) 현재 Raw 16-bit Signed 값</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HexValue))]
    [NotifyPropertyChangedFor(nameof(UnsignedValue))]
    [NotifyPropertyChangedFor(nameof(AsciiCharPreview))]
    private short _wordValue;

    /// <summary>연속 워드 해석 값 또는 부가 표시 문자열 (예: LOT 문자열, Float 해석값 등)</summary>
    [ObservableProperty]
    private string _displayValue = string.Empty;

    /// <summary>Bit 상태 텍스트 ("ON" / "OFF")</summary>
    public string BitStateText => BitValue ? "ON" : "OFF";

    /// <summary>16-bit Word의 16진수(Hex) 표현 (예: "0x01F4")</summary>
    public string HexValue => $"0x{(ushort)WordValue:X4}";

    /// <summary>16-bit Word의 부호 없는 정수(UInt16) 표현 (0 ~ 65535)</summary>
    public ushort UnsignedValue => (ushort)WordValue;

    /// <summary>1 Word(2 Bytes)를 ASCII 2글자로 해석한 미리보기</summary>
    public string AsciiCharPreview
    {
        get
        {
            byte low = (byte)(WordValue & 0xFF);
            byte high = (byte)((WordValue >> 8) & 0xFF);
            char c1 = (low >= 32 && low <= 126) ? (char)low : '.';
            char c2 = (high >= 32 && high <= 126) ? (char)high : '.';
            return $"{c1}{c2}";
        }
    }
}
