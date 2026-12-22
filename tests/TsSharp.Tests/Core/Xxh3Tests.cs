// Test vectors produced by github.com/zeebo/xxh3 v1.1.0 (Hash128 over bytes b[i] = byte(i*7 + 3), and HashString128).
#nullable disable
using TsSharp.Core;
using Xunit;

namespace TsSharp.Tests.CoreTests;

public class Xxh3Tests
{
    [Theory]
    [InlineData(0, 0x99aa06d3014798d8UL, 0x6001c324468d497fUL)]
    [InlineData(1, 0x22bbb76b211a39baUL, 0x13e608bc156defedUL)]
    [InlineData(2, 0xa6b9dd53b1448722UL, 0x1c9074b93943b86cUL)]
    [InlineData(3, 0xce31763cbf8245a5UL, 0xa9088dda485b481cUL)]
    [InlineData(4, 0x47197970590746b1UL, 0x788a609154b0fe20UL)]
    [InlineData(7, 0xa051eefb8df8740eUL, 0x7af1e487627dd4bcUL)]
    [InlineData(8, 0xe3bc8a5f46171555UL, 0x3cd024e3d63a1588UL)]
    [InlineData(9, 0xc72c88247a9a56d7UL, 0xeafab1c7f123109fUL)]
    [InlineData(16, 0xce0b9647ab24f884UL, 0x60d75c5e47d40a24UL)]
    [InlineData(17, 0xbfd327edcc2fbd12UL, 0xeeed7654312a26d7UL)]
    [InlineData(31, 0x670ee2d79d2552f8UL, 0x262deca043341a5bUL)]
    [InlineData(32, 0x4f130f27ab6baf45UL, 0xd761fd22e8ad5262UL)]
    [InlineData(33, 0xd15b272993d9830fUL, 0x4193c535612ac940UL)]
    [InlineData(64, 0xfed953fe6a8b2b63UL, 0xaa549d72c69cd267UL)]
    [InlineData(65, 0x9f5580903f79bec3UL, 0x43622ea01271a860UL)]
    [InlineData(96, 0x2a350495986db37aUL, 0x0ab63bcfbc907abbUL)]
    [InlineData(97, 0x3ffe2e0f781d623cUL, 0x8d17d1afec22619eUL)]
    [InlineData(128, 0x1b1962a096bac78bUL, 0xc580008b6c92ac53UL)]
    [InlineData(129, 0x293e4968c4619023UL, 0xbd91ce7ace4d385bUL)]
    [InlineData(200, 0x32200a52a918beafUL, 0x380142cdd5843bbdUL)]
    [InlineData(240, 0xad46c1021b076bc7UL, 0x04e0b5f034bee80bUL)]
    [InlineData(241, 0xac6c3492c3d6b45dUL, 0x8beadd3a8874fe17UL)]
    [InlineData(255, 0xd054b43eb9c37cd3UL, 0xb67b6637a76e6c39UL)]
    [InlineData(256, 0x77f21db933350c7eUL, 0x3c38817f6d79c0daUL)]
    [InlineData(1000, 0x6bcc7eff62da44c2UL, 0x6c4f14bd97bd9e82UL)]
    [InlineData(1024, 0x18bc0eaca9a33636UL, 0x9b81661c641c72b1UL)]
    [InlineData(1025, 0xbf447251cfa98d7cUL, 0x806c2072ed713576UL)]
    [InlineData(2048, 0xf81f6e8f418d8075UL, 0xabe604813ba62ed1UL)]
    [InlineData(2049, 0xfc9da7340154dc6cUL, 0x55aed42c9f1554b6UL)]
    [InlineData(5000, 0xc98ae385d09887ccUL, 0x799aaddd7339581dUL)]
    public void Hash128MatchesGo(int n, ulong hi, ulong lo)
    {
        var b = new byte[n];
        for (var i = 0; i < n; i++)
        {
            b[i] = (byte)(i * 7 + 3);
        }
        Assert.Equal(new Uint128(hi, lo), Xxh3.Hash128(b));
    }

    [Theory]
    [InlineData("-", 0xeb7df54fc0abac3fUL, 0xde2fb8d1c1a20f76UL)]
    [InlineData("*", 0x14c9ae9594c463c4UL, 0x79d03016b7aeed0dUL)]
    [InlineData("#", 0x3fa0d17948f5c24fUL, 0x6a81ae5441d08140UL)]
    [InlineData("<", 0xbeff62be44bc9be4UL, 0x429e81bc6744101cUL)]
    [InlineData(">", 0x275810d2c0a53838UL, 0x5e03d77c392f4884UL)]
    public void HashString128MatchesGo(string s, ulong hi, ulong lo) =>
        Assert.Equal(new Uint128(hi, lo), Xxh3.HashString128(s));

    // Hash (64-bit), the same inputs; zeebo's streaming Hasher.Sum64 agreed for every length (split in halves).
    [Theory]
    [InlineData(0, 0x2d06800538d394c2UL)] // stream true
    [InlineData(1, 0x13e608bc156defedUL)] // stream true
    [InlineData(2, 0x1c9074b93943b86cUL)] // stream true
    [InlineData(3, 0xa9088dda485b481cUL)] // stream true
    [InlineData(4, 0x6d9253b16c8b1ed3UL)] // stream true
    [InlineData(7, 0x8e8291ad89127e2eUL)] // stream true
    [InlineData(8, 0x60539db630471163UL)] // stream true
    [InlineData(9, 0xfeff668361d723a8UL)] // stream true
    [InlineData(16, 0xb8c859b0f030b585UL)] // stream true
    [InlineData(17, 0x714a04408e79b80fUL)] // stream true
    [InlineData(32, 0x19ff4ee1d6ba1a55UL)] // stream true
    [InlineData(33, 0x3e44983ad21679c8UL)] // stream true
    [InlineData(64, 0x287eb1fa9e4be2c1UL)] // stream true
    [InlineData(65, 0x829218de4d798646UL)] // stream true
    [InlineData(96, 0xf084e7cfbc624743UL)] // stream true
    [InlineData(97, 0x1daa83271a8e7b7cUL)] // stream true
    [InlineData(128, 0x67425a03650261bfUL)] // stream true
    [InlineData(129, 0xc664bf3311c6abc4UL)] // stream true
    [InlineData(200, 0x746cd0025327bf5bUL)] // stream true
    [InlineData(240, 0x64556dc6b462a6cfUL)] // stream true
    [InlineData(241, 0x8beadd3a8874fe17UL)] // stream true
    [InlineData(500, 0xb8bc3e5683ce226aUL)] // stream true
    [InlineData(1024, 0x9b81661c641c72b1UL)] // stream true
    [InlineData(1025, 0x806c2072ed713576UL)] // stream true
    [InlineData(3000, 0xc89178bb873c6b3dUL)] // stream true
    public void Hash64MatchesGo(int n, ulong expected)
    {
        var b = new byte[n];
        for (var i = 0; i < n; i++)
        {
            b[i] = (byte)(i * 7 + 3);
        }
        Assert.Equal(expected, Xxh3.Hash64(b));
    }

    // The chunked path for file-sized strings (HashString128 over 1 MB of UTF-8) must equal Hash128 of the whole
    // encoding: lengths around the block and stripe boundaries, chunk sizes that split blocks, multi-byte characters
    // and surrogate pairs at chunk edges, and lone surrogates (encoded as U+FFFD).
    [Fact]
    public void HashString128ChunkedMatchesWholeEncoding()
    {
        var rng = new System.Random(24);
        string[] alphabet = ["a", "z", " ", "\n", "\u00e9", "\u4e2d", "\ud83d\ude00", "\ud800", "\udc00"];
        foreach (var length in new[] { 241, 255, 256, 300, 1000, 1023, 1024, 1025, 1088, 2047, 2048, 2049, 5000, 70000 })
        {
            foreach (var ascii in new[] { true, false })
            {
                var sb = new System.Text.StringBuilder();
                while (sb.Length < length)
                {
                    sb.Append(ascii ? ((char)('a' + rng.Next(26))).ToString() : alphabet[rng.Next(alphabet.Length)]);
                }
                var s = sb.ToString(0, length);
                var expected = Xxh3.Hash128(System.Text.Encoding.UTF8.GetBytes(s));
                foreach (var chunk in new[] { 2, 3, 63, 64, 341, 342, 1024, 8192 })
                {
                    Assert.Equal(expected, Xxh3.hashString128Chunked(s, chunk));
                }
            }
        }
        var big = new string('x', 400_000) + "\u4e2d" + new string('y', 1000);
        Assert.Equal(Xxh3.Hash128(System.Text.Encoding.UTF8.GetBytes(big)), Xxh3.HashString128(big));
    }
}
