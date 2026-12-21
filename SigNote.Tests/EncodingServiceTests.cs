using System.Text;
using SigNote.Core.Files.Services;

namespace SigNote.Tests;

public class EncodingServiceTests
{
    [Fact]
    public void Decode_Utf8NoBom()
    {
        (string text, string encoding) = EncodingService.Decode(Encoding.UTF8.GetBytes("你好 world"));
        Assert.Equal("你好 world", text);
        Assert.Equal("utf-8", encoding);
    }

    [Fact]
    public void Decode_Utf8Bom()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("笔记")];
        (string text, string encoding) = EncodingService.Decode(bytes);
        Assert.Equal("笔记", text);
        Assert.Equal("utf-8-bom", encoding);
    }

    [Fact]
    public void Decode_Utf16LeAndBe()
    {
        byte[] le = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("abc")];
        byte[] be = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("abc")];
        Assert.Equal(("abc", "utf-16le"), EncodingService.Decode(le));
        Assert.Equal(("abc", "utf-16be"), EncodingService.Decode(be));
    }

    [Fact]
    public void Decode_FallsBackToGb18030()
    {
        byte[] gbk = [0xC4, 0xE3, 0xBA, 0xC3]; // 你好（GBK）
        (string text, string encoding) = EncodingService.Decode(gbk);
        Assert.Equal("你好", text);
        Assert.Equal("gb18030", encoding);
    }

    [Fact]
    public void Encode_RoundTripsAllSupportedEncodings()
    {
        foreach (string name in EncodingService.SupportedNames)
        {
            byte[] bytes = EncodingService.Encode("SigNote 笔记 line1\nline2", name);
            (string text, string detected) = EncodingService.Decode(bytes);
            Assert.Equal("SigNote 笔记 line1\nline2", text);
            Assert.Equal(name, detected);
        }
    }

    [Theory]
    [InlineData("a\nb\n", "lf")]
    [InlineData("a\r\nb\r\n", "crlf")]
    [InlineData("a\rb\r", "cr")]
    [InlineData("plain", "lf")]
    public void DetectEol_Works(string text, string expected)
    {
        Assert.Equal(expected, EncodingService.DetectEol(text));
    }

    [Fact]
    public void NormalizeEol_Converts()
    {
        Assert.Equal("a\r\nb", EncodingService.NormalizeEol("a\nb", "crlf"));
        Assert.Equal("a\nb", EncodingService.NormalizeEol("a\r\nb", "lf"));
        Assert.Equal("a\rb", EncodingService.NormalizeEol("a\r\nb", "cr"));
    }

    [Fact]
    public void LooksBinary_DetectsNul()
    {
        Assert.True(EncodingService.LooksBinary([0x50, 0x4B, 0x00, 0x01]));
        Assert.False(EncodingService.LooksBinary(Encoding.UTF8.GetBytes("普通文本")));
    }
}
