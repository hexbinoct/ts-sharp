// Ported from TypeScript v7.1.2: tsc/internal/ast/positionmap_test.go (UTF-8 offsets are those of the C# string
// encoded as UTF-8; the Go tests index the UTF-8 string, so offsets are computed with Encoding.UTF8 here).
using System.Text;
using TsSharp.Ast;
using Xunit;

namespace TsSharp.Tests.Ast;

public class PositionMapTests
{
    private static int Utf8Len(string s) => Encoding.UTF8.GetByteCount(s);

    [Fact]
    public void ASCII()
    {
        var text = "const x = 1;";
        var pm = AstUtil.ComputePositionMap(text);
        Assert.True(pm.IsAsciiOnly());
        for (var i = 0; i <= text.Length; i++)
        {
            Assert.Equal(i, pm.UTF8ToUTF16(i));
            Assert.Equal(i, pm.UTF16ToUTF8(i));
        }
    }

    [Fact]
    public void TwoByte()
    {
        // "café" — é (U+00E9) is 2 bytes UTF-8, 1 code unit UTF-16
        var text = "const café = 1;\nconst x = 2;";
        var pm = AstUtil.ComputePositionMap(text);
        Assert.False(pm.IsAsciiOnly());
        for (var i = 0; i < 10; i++) Assert.Equal(i, pm.UTF8ToUTF16(i));
        Assert.Equal(9, pm.UTF8ToUTF16(9));
        Assert.Equal(10, pm.UTF8ToUTF16(11));
        var xUTF8 = Utf8Len(text[..text.LastIndexOf('x')]);
        Assert.Equal(xUTF8 - 1, pm.UTF8ToUTF16(xUTF8));
        Assert.Equal(xUTF8, pm.UTF16ToUTF8(xUTF8 - 1));
    }

    [Fact]
    public void FourByte()
    {
        // 🎉 (U+1F389) is 4 bytes UTF-8, 2 code units UTF-16
        var text = "const a = \"🎉\";" + "\nconst b = 2;";
        var pm = AstUtil.ComputePositionMap(text);
        Assert.False(pm.IsAsciiOnly());
        var bUTF8 = Utf8Len(text[..text.LastIndexOf('b')]);
        var bUTF16 = bUTF8 - 2; // delta of 2 from emoji
        Assert.Equal(bUTF16, pm.UTF8ToUTF16(bUTF8));
        Assert.Equal(bUTF8, pm.UTF16ToUTF8(bUTF16));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 1)] // start of 🎉
    [InlineData(6, 3)] // x
    [InlineData(7, 4)] // end
    public void MultipleNonASCII(int utf8, int utf16)
    {
        var pm = AstUtil.ComputePositionMap("à🎉x");
        Assert.Equal(utf16, pm.UTF8ToUTF16(utf8));
        Assert.Equal(utf8, pm.UTF16ToUTF8(utf16));
    }

    [Fact]
    public void LoneSurrogateSentinel()
    {
        // Go encodes the lone surrogate U+D800 as 3 WTF-8 bytes; here the text is UTF-16 with a lone surrogate.
        var text = "a\uD800b";
        var pm = AstUtil.ComputePositionMap(text);
        Assert.False(pm.IsAsciiOnly());
        const int utf8Len = 5; // 1 + 3 + 1
        Assert.Equal(3, pm.UTF8ToUTF16(utf8Len));
        Assert.Equal(utf8Len - 1, pm.UTF16ToUTF8(2));
    }

    [Fact]
    public void Roundtrip()
    {
        var text = "let café = \"🎉\"; // naïve";
        var pm = AstUtil.ComputePositionMap(text);
        var utf16Len = pm.UTF8ToUTF16(Utf8Len(text));
        Assert.Equal(text.Length, utf16Len);
        for (var i = 0; i <= utf16Len; i++)
        {
            Assert.Equal(i, pm.UTF8ToUTF16(pm.UTF16ToUTF8(i)));
        }
    }
}
