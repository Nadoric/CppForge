using System.Globalization;
using System.IO;
using System.Text;

namespace CppForge.Services;

/// <summary>
/// 按行读取子进程输出：每行先按 UTF-8 严格解码，失败再按系统 ANSI 代码页（中文系统为 GBK）解码。
/// MinGW 工具输出的文件路径通常是 ANSI，而源码片段通常是 UTF-8，这样两者都能正确显示。
/// </summary>
public static class SmartLineReader
{
    static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static Encoding Ansi
    {
        get
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage); }
            catch { return new UTF8Encoding(false); }
        }
    }

    public static string Decode(byte[] bytes, int index, int count)
    {
        try { return StrictUtf8.GetString(bytes, index, count); }
        catch (DecoderFallbackException) { return Ansi.GetString(bytes, index, count); }
    }

    public static async Task PumpAsync(Stream stream, Action<string> onLine)
    {
        var buf = new byte[8192];
        var line = new MemoryStream();
        void Flush()
        {
            var arr = line.GetBuffer();
            int len = (int)line.Length;
            if (len > 0 && arr[len - 1] == '\r') len--;
            onLine(Decode(arr, 0, len));
            line.SetLength(0);
        }
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buf).ConfigureAwait(false)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] == (byte)'\n') Flush();
                    else line.WriteByte(buf[i]);
                }
            }
            if (line.Length > 0) Flush();
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
}
