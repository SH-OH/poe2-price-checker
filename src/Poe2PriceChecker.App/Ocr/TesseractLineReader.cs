using System.IO;
using System.Runtime.InteropServices;
using Poe2PriceChecker.Core;
using Poe2PriceChecker.Core.Rewards;

namespace Poe2PriceChecker.App.Ocr;

/// <summary>
/// 화면 글자 읽기. 공개 글자 인식 엔진 Tesseract를 이 컴퓨터 안에서 돌린다. 그림을 밖으로 보내지 않고 파일로 남기지도 않는다.
/// 윈도우에 들어 있는 글자 인식은 언어 팩이 있어야 해서 쓰지 않는다.
/// 한 번에 한 곳에서만 쓴다(여러 스레드에서 함께 부르면 안 된다).
/// </summary>
internal sealed class TesseractLineReader : ILineReader, IDisposable
{
    private const string Library = "tesseract55";
    private const int LstmOnly = 1;
    private const int SingleLine = 7;

    private IntPtr handle;

    /// <exception cref="DllNotFoundException">엔진 파일이나 그 파일이 쓰는 Visual C++ 런타임이 없다.</exception>
    public TesseractLineReader(GameLanguage language)
    {
        var name = language == GameLanguage.Korean ? "kor" : "eng";
        var data = LanguageData(name);
        handle = TessBaseAPICreate();
        if (TessBaseAPIInit5(handle, data, data.Length, name, LstmOnly, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, 0, 0) != 0)
        {
            Dispose();
            throw new InvalidOperationException($"글자 인식 엔진을 준비하지 못했습니다({name}).");
        }

        TessBaseAPISetPageSegMode(handle, SingleLine);
    }

    public string ReadLine(GrayImage line)
    {
        ObjectDisposedException.ThrowIf(handle == IntPtr.Zero, this);
        TessBaseAPISetImage(handle, line.Pixels, line.Width, line.Height, 1, line.Width);
        TessBaseAPISetSourceResolution(handle, 300);
        var text = TessBaseAPIGetUTF8Text(handle);
        try
        {
            return Marshal.PtrToStringUTF8(text) ?? string.Empty;
        }
        finally
        {
            TessDeleteText(text);
            TessBaseAPIClear(handle);
        }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero)
        {
            TessBaseAPIDelete(handle);
            handle = IntPtr.Zero;
        }
    }

    private static byte[] LanguageData(string name)
    {
        using var stream = typeof(TesseractLineReader).Assembly.GetManifestResourceStream($"Poe2PriceChecker.{name}.traineddata")
            ?? throw new InvalidOperationException($"프로그램에 글자 인식 자료({name})가 없습니다.");
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    [DllImport(Library)]
    private static extern IntPtr TessBaseAPICreate();

    [DllImport(Library)]
    private static extern void TessBaseAPIDelete(IntPtr handle);

    [DllImport(Library)]
    private static extern int TessBaseAPIInit5(
        IntPtr handle, byte[] data, int dataSize, [MarshalAs(UnmanagedType.LPUTF8Str)] string language, int mode,
        IntPtr configs, int configsSize, IntPtr variableNames, IntPtr variableValues, nuint variableCount, int onlyNonDebug);

    [DllImport(Library)]
    private static extern void TessBaseAPISetPageSegMode(IntPtr handle, int mode);

    [DllImport(Library)]
    private static extern void TessBaseAPISetImage(IntPtr handle, byte[] pixels, int width, int height, int bytesPerPixel, int bytesPerLine);

    [DllImport(Library)]
    private static extern void TessBaseAPISetSourceResolution(IntPtr handle, int pixelsPerInch);

    [DllImport(Library)]
    private static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr handle);

    [DllImport(Library)]
    private static extern void TessBaseAPIClear(IntPtr handle);

    [DllImport(Library)]
    private static extern void TessDeleteText(IntPtr text);
}
