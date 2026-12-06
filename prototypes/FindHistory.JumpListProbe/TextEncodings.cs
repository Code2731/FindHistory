using System.Globalization;
using System.Text;

namespace FindHistory.JumpListProbe;

internal static class TextEncodings
{
    public static readonly Encoding Ansi = CreateAnsi();

    private static Encoding CreateAnsi()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (Exception)
        {
            return Encoding.Latin1;
        }
    }
}