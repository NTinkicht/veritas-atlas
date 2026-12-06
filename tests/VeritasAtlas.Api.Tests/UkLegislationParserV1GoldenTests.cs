using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using VeritasAtlas.Domain.Parsing;

namespace VeritasAtlas.Api.Tests;

/// <summary>
/// VER-P0-07 verification (#482): a golden vector for the shipped parser. The expected values below
/// were computed independently of the .NET code (Python, RFC 8785 serialization of the identity
/// object, SHA-256) and are pinned as literals, so a change to the parser, the normalization, the
/// identity object or the digest rules fails here instead of silently minting different references.
/// The fixture is hand-written and SYNTHETIC.
/// </summary>
[TestClass]
public sealed class UkLegislationParserV1GoldenTests
{
    private const string Uri = "https://www.legislation.gov.uk/synthetic/act/1";
    private const string Record = "synthetic-record-1";

    private const string Doc =
        "<Legislation SchemaVersion=\"1\"><P1 id=\"s1\">Section   one\n text.</P1><P1 id=\"s2\">Section two.</P1></Legislation>";

    private const string GoldenSha = "431b4001b3a9c99b54691412d50a6d68654f6ed8a840b1dd19c713ae3520eb93";
    private const string GoldenRef = "ev1:d00338fe04622db88598e95af2e7758dde88effd388a28b951f0f4ffe401ec4b";

    private static ParserOutput Parse(string xml)
    {
        var bytes = Encoding.UTF8.GetBytes(xml);
        return UkLegislationParserV1.Parse(bytes, Uri, Record, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    [TestMethod]
    public void TheSyntheticDocumentYieldsTheIndependentlyComputedReferenceAndChunks()
    {
        Assert.AreEqual(GoldenSha, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Doc))));
        var output = Parse(Doc);
        Assert.IsTrue(output.Succeeded);
        Assert.AreEqual(GoldenRef, output.ParentEvidenceRef);
        Assert.AreEqual(2, output.Chunks.Count);
        Assert.AreEqual((0, "s1", "Section one text.", "e713e7d6a8b29833d5f4668b8533f36236c8cc84582b78a93c334feb84ef7c2f"),
            (output.Chunks[0].Ordinal, output.Chunks[0].ElementId, output.Chunks[0].Text, output.Chunks[0].TextSha256));
        Assert.AreEqual((1, "s2", "Section two.", "a3d8fb1497b4181f6b2902facea7164f5417c09258b1dbd6d77f5a2b6796ddaa"),
            (output.Chunks[1].Ordinal, output.Chunks[1].ElementId, output.Chunks[1].Text, output.Chunks[1].TextSha256));
        Assert.IsTrue(output.Chunks.All(c => c.ParentEvidenceRef == GoldenRef));
    }

    [TestMethod]
    public void RepeatedParsesAreByteIdenticalAndAChangedByteMovesTheGoldenReference()
    {
        Assert.AreEqual(GoldenRef, Parse(Doc).ParentEvidenceRef);
        Assert.AreEqual(GoldenRef, Parse(Doc).ParentEvidenceRef);
        // Positive control for the pin: a one-byte change of the original bytes is not the golden reference.
        Assert.AreNotEqual(GoldenRef, Parse(Doc.Replace("two", "tWo", StringComparison.Ordinal)).ParentEvidenceRef);
    }

    [TestMethod]
    public void WhitespaceNormalizationChangesChunkTextButNeverTheOriginalByteReference()
    {
        var spaced = Doc.Replace("Section two.", "Section   two.", StringComparison.Ordinal);
        var output = Parse(spaced);
        Assert.AreEqual("Section two.", output.Chunks[1].Text);
        Assert.AreNotEqual(GoldenRef, output.ParentEvidenceRef, "the reference binds the ORIGINAL bytes, not the normalized text");
    }
}
