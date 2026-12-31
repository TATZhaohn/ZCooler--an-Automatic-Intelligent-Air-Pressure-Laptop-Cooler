namespace ZCooler;

// ESP32 println 使用 CRLF。逐字节消费，过长或包含非数字的行整体忽略。
public sealed class StatusFrames
{
    private readonly char[] digits = new char[9];
    private int length;
    private bool invalid, cr;
    public string? Push(byte value)
    {
        if (value == '\n')
        {
            string? result = !invalid && length == digits.Length ? new string(digits) : null;
            length = 0;
            invalid = cr = false;
            return result;
        }
        if (cr) invalid = true;
        if (value == '\r') cr = true;
        else if (value < '0' || value > '9' || length >= digits.Length) invalid = true;
        else digits[length++] = (char)value;
        return null;
    }
}
