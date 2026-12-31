using Obp.Core.Cbor;

namespace Obp.Core.Tests;

public class CborTreeTests
{
    private static byte[] Hex(string h) => Convert.FromHexString(h.Replace(" ", ""));

    [Theory]
    [InlineData("A2 1818 00 20 00")] // {24:0, -1:0}: gemengde sleuteltypes
    [InlineData("A2 6161 00 01 00")] // {"a":0, 1:0}: gemengde sleuteltypes
    public void Weigert_gemengde_sleuteltypes(string hex)
    {
        var ex = Assert.Throws<CborRejectException>(() => CborTree.Read(Hex(hex)));
        Assert.Equal(RejectReason.NietCanoniek, ex.Reason);
    }

    [Theory]
    [InlineData("A2 02 00 01 00")]       // sleutels niet gesorteerd
    [InlineData("18 05")]                // 5 niet in kortste vorm
    [InlineData("9F 01 FF")]             // indefinite array
    [InlineData("5F 41 00 FF")]          // indefinite bytes
    [InlineData("A2 01 00 01 00")]       // dubbele sleutel
    public void Weigert_niet_canoniek(string hex)
    {
        var ex = Assert.Throws<CborRejectException>(() => CborTree.Read(Hex(hex)));
        Assert.Equal(RejectReason.NietCanoniek, ex.Reason);
    }

    [Theory]
    [InlineData("F9 3C00")]  // float16
    [InlineData("F5")]       // true
    [InlineData("C1 00")]    // tag
    public void Weigert_niet_toegestane_types(string hex)
    {
        var ex = Assert.Throws<CborRejectException>(() => CborTree.Read(Hex(hex)));
        Assert.Equal(RejectReason.Schema, ex.Reason);
    }

    [Theory]
    [InlineData("A4 17 00 1818 00 18FF 00 190100 00")] // {23,24,255,256}
    [InlineData("A2 61 61 00 62 6161 00")]              // {"a":0,"aa":0}
    [InlineData("83 F6 40 20")]                         // [null, h'', -1]
    public void Leest_en_schrijft_byte_voor_byte_terug(string hex)
    {
        var bytes = Hex(hex);
        var node = CborTree.Read(bytes);
        Assert.Equal(bytes, CborTree.Write(node));
    }

    [Fact]
    public void Weigert_trailing_bytes()
    {
        var ex = Assert.Throws<CborRejectException>(() => CborTree.Read(Hex("00 00")));
        Assert.Equal(RejectReason.NietCanoniek, ex.Reason);
    }

    [Fact]
    public void Nesting_maximaal_16_niveaus()
    {
        // 15 geneste arrays rond een getal: 16 niveaus, toegestaan.
        var zestien = Hex(string.Concat(Enumerable.Repeat("81", 15)) + "00");
        Assert.Equal(zestien, CborTree.Write(CborTree.Read(zestien)));

        // 16 geneste arrays rond een getal: 17 niveaus, te diep.
        var zeventien = Hex(string.Concat(Enumerable.Repeat("81", 16)) + "00");
        var ex = Assert.Throws<CborRejectException>(() => CborTree.Read(zeventien));
        Assert.Equal(RejectReason.Schema, ex.Reason);
    }
}
