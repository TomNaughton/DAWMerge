using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class LosslessXmlRoundTripTests
{
    private const string StreamId = "test:xml";

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Ableton MajorVersion=\"5\" MinorVersion=\"12.0\" SchemaChangeCount=\"3\">\n  <LiveSet>\n    <Tracks/>\n  </LiveSet>\n</Ableton>\n")]
    [InlineData("<root a='single' b=\"double\" c=\"\"/>")]
    [InlineData("<root><empty/><also-empty /></root>")]
    [InlineData("<!-- lead --><root><!-- inside --><child>x</child></root><!-- trail -->")]
    [InlineData("<root><![CDATA[<not> markup & entities ]]></root>")]
    [InlineData("<root>mixed <b>bold</b> text &amp; more</root>")]
    [InlineData("<root value=\"a &amp; b &#65; &#x42; &lt;&gt; &quot; &apos;\">text &amp; &#x1F600;</root>")]
    [InlineData("<root>\t<child\tvalue=\"tab\"/>\r\n\t<other>crlf</other>\r\n</root>")]
    [InlineData("<root>\n  <ProcessorState>0F0011223344\nAABBCCDD</ProcessorState>\n</root>")]
    [InlineData("<?xml version=\"1.0\"?>\n<!DOCTYPE root SYSTEM \"ignored.dtd\">\n<root/>")]
    [InlineData("<root>  spaced   text  </root>")]
    [InlineData("<root><?pi target data?></root>")]
    [InlineData("\uFEFF<root/>")]
    public void NoOpEncode_IsByteIdentical(string xml)
    {
        var document = LosslessXmlParser.Parse(xml, StreamId);

        Assert.Equal(xml, document.Text);
        Assert.Equal(xml, Encoding.UTF8.GetString(document.Encode()));
        Assert.Equal(xml, Encoding.UTF8.GetString(document.Apply([]).Encode()));

        var stream = Assert.Single(document.Streams);
        Assert.Equal(StreamId, stream.Id);
        Assert.Equal(xml, stream.Text);
    }

    [Fact]
    public void SpansAndAttributes_AreExact()
    {
        const string xml = "<A x=\"1\" y='two'><B/><C>hello</C></A>";
        var document = LosslessXmlParser.Parse(xml, StreamId);
        var root = document.Root;

        Assert.Equal("A", root.Name);
        Assert.Equal(0, root.Start);
        Assert.Equal(xml.Length, root.End);
        Assert.Equal(xml.IndexOf('>') + 1, root.ContentStart);
        Assert.Equal(xml.IndexOf("</A>", StringComparison.Ordinal), root.ContentEnd);
        Assert.False(root.IsSelfClosing);

        Assert.Equal(["x", "y"], root.Attributes.Select(static attribute => attribute.Name));
        var x = root.Attributes[0];
        Assert.Equal("1", x.Value);
        Assert.Equal("1", x.RawValue);
        Assert.Equal('"', x.Quote);
        Assert.Equal(xml.IndexOf("\"1\"", StringComparison.Ordinal) + 1, x.ValueStart);
        Assert.Equal(1, x.ValueLength);

        var y = root.Attributes[1];
        Assert.Equal("two", y.Value);
        Assert.Equal('\'', y.Quote);
        Assert.Equal("two", xml.Substring(y.ValueStart, y.ValueLength));

        Assert.True(document.TryGetAttributeSpan(root, "y", out var spanStart, out var spanLength));
        Assert.Equal(y.ValueStart, spanStart);
        Assert.Equal(3, spanLength);
        Assert.False(document.TryGetAttributeSpan(root, "missing", out _, out _));

        var children = root.ChildElements.ToArray();
        Assert.Equal(2, children.Length);
        Assert.True(children[0].IsSelfClosing);
        Assert.Equal(children[0].End, children[0].ContentStart);
        Assert.Equal(children[0].End, children[0].ContentEnd);

        var textNode = Assert.IsType<XmlTextNode>(children[1].Children[0]);
        Assert.Equal("hello", textNode.Text);
        Assert.Equal("hello", textNode.Raw);
    }

    [Fact]
    public void FindByIndexPath_ResolvesChildElementsOnly()
    {
        const string xml = "<A><!-- c --><B><D>1</D><E>2</E></B><C/></A>";
        var document = LosslessXmlParser.Parse(xml, StreamId);

        Assert.Same(document.Root, document.FindByIndexPath(string.Empty));
        Assert.Equal("B", document.FindByIndexPath("0").Name);
        Assert.Equal("C", document.FindByIndexPath("1").Name);
        Assert.Equal("E", document.FindByIndexPath("0/1").Name);
        Assert.Null(document.TryFindByIndexPath("2"));
        Assert.Null(document.TryFindByIndexPath("0/2"));
        Assert.Null(document.TryFindByIndexPath("0/-1"));
        Assert.Null(document.TryFindByIndexPath("bogus"));
        Assert.Throws<KeyNotFoundException>(() => document.FindByIndexPath("0/9"));
        Assert.Throws<FormatException>(() => document.FindByIndexPath("0//1"));
    }

    [Fact]
    public void Splices_ReplaceViaSpans_AndReparse()
    {
        const string xml = "<root><name Value=\"Drums\"/><tempo Value=\"120\"/></root>";
        var document = LosslessXmlParser.Parse(xml, StreamId);
        var name = document.FindByIndexPath("0");
        Assert.True(document.TryGetAttributeSpan(name, "Value", out var start, out var length));
        Assert.Equal("Drums", xml.Substring(start, length));

        var patched = document.Apply([new TextSplice(StreamId, start, length, "Kick &amp; Snare")]);

        Assert.Equal("<root><name Value=\"Kick &amp; Snare\"/><tempo Value=\"120\"/></root>", patched.Text);
        Assert.Equal("Kick & Snare", patched.FindByIndexPath("0").GetAttribute("Value"));
        Assert.Equal(xml, document.Text);
    }

    [Fact]
    public void Splices_RejectOverlapBoundsAndWrongStream()
    {
        const string xml = "<root>abcdef</root>";
        var document = LosslessXmlParser.Parse(xml, StreamId);

        Assert.Throws<ArgumentException>(() => document.Apply([new TextSplice("other:stream", 0, 1, "x")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Apply([new TextSplice(StreamId, -1, 1, "x")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Apply([new TextSplice(StreamId, 0, xml.Length + 1, "x")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.Apply([new TextSplice(StreamId, xml.Length, 1, "x")]));
        Assert.Throws<ArgumentException>(() => document.Apply(
        [
            new TextSplice(StreamId, 6, 3, "XYZ"),
            new TextSplice(StreamId, 8, 2, "Q"),
        ]));

        var patched = document.Apply(
        [
            new TextSplice(StreamId, 6, 0, "1"),
            new TextSplice(StreamId, 6, 0, "2"),
            new TextSplice(StreamId, 6, 3, "ZZZ"),
        ]);
        Assert.Equal("<root>12ZZZdef</root>", patched.Text);
    }

    [Fact]
    public void Entities_DecodeKnownAndRejectUnknown()
    {
        Assert.Equal("a & b < c > d \" e ' f", LosslessXmlParser.DecodeEntities("a &amp; b &lt; c &gt; d &quot; e &apos; f"));
        Assert.Equal("AB", LosslessXmlParser.DecodeEntities("&#65;&#x42;"));
        Assert.Equal("😀", LosslessXmlParser.DecodeEntities("&#x1F600;"));

        var unknown = Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<root>&nbsp;</root>", StreamId));
        Assert.Contains("offset", unknown.Message, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<root attr=\"&foo;\"/>", StreamId));
        Assert.Throws<FormatException>(() => LosslessXmlParser.DecodeEntities("&#x110000;"));
        Assert.Throws<FormatException>(() => LosslessXmlParser.DecodeEntities("&#0;"));
        Assert.Throws<FormatException>(() => LosslessXmlParser.DecodeEntities("&amp"));

        var document = LosslessXmlParser.Parse("<root attr=\"&#65;\">&#66;</root>", StreamId);
        Assert.Equal("A", document.Root.GetAttribute("attr"));
        var textNode = Assert.IsType<XmlTextNode>(document.Root.Children[0]);
        Assert.Equal("B", textNode.Text);
        Assert.Equal("&#66;", textNode.Raw);
    }

    [Fact]
    public void Doctype_IsOpaque_AndEntityDeclarationsAreRejected()
    {
        const string withDoctype = "<!DOCTYPE root>\n<root/>";
        var document = LosslessXmlParser.Parse(withDoctype, StreamId);
        Assert.Equal(withDoctype, Encoding.UTF8.GetString(document.Encode()));

        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<!DOCTYPE root [<!ENTITY x \"y\">]><root/>", StreamId));
        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<!ENTITY x \"y\"><root/>", StreamId));
        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<root/><!DOCTYPE root>", StreamId));
        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse("<root>&custom;</root>", StreamId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<root>")]
    [InlineData("<root><child></root>")]
    [InlineData("<root></other>")]
    [InlineData("<a/><b/>")]
    [InlineData("</root>")]
    [InlineData("<root attr/>")]
    [InlineData("<root attr=value/>")]
    [InlineData("<root attr=\"unterminated/>")]
    [InlineData("<root><!-- unterminated</root>")]
    [InlineData("<root><![CDATA[unterminated</root>")]
    [InlineData("stray<root/>")]
    public void InvalidXml_ThrowsFormatException(string xml)
    {
        Assert.Throws<FormatException>(() => LosslessXmlParser.Parse(xml, StreamId));
    }

    [Fact]
    public void Reindent_ReformatsElementContent_AndKeepsTextVerbatim()
    {
        const string raw = "      <Device Kind=\"Plugin\" >\n\t\t<Name Value=\"Serum\"/>\n    <Text>  keep   my   spacing  </Text>\n      </Device>";

        var reindented = XmlTextWriter.Reindent(raw, "  ", "    ", "\n");

        Assert.Equal(
            "    <Device Kind=\"Plugin\">\n      <Name Value=\"Serum\"/>\n      <Text>  keep   my   spacing  </Text>\n    </Device>",
            reindented);
    }

    [Fact]
    public void SerializeElement_FormatsMixedContentInline_AndEscapes()
    {
        var document = LosslessXmlParser.Parse(
            "<root>\n  <Mixed>a <b x=\"1\">c</b> d</Mixed>\n  <Empty></Empty>\n  <Self />\n</root>",
            StreamId);
        var children = document.Root.ChildElements.ToArray();

        Assert.Equal("<Mixed>a <b x=\"1\">c</b> d</Mixed>", XmlTextWriter.SerializeElement(children[0], "  ", string.Empty, "\n"));
        Assert.Equal("<Empty></Empty>", XmlTextWriter.SerializeElement(children[1], "  ", string.Empty, "\n"));
        Assert.Equal("<Self/>", XmlTextWriter.SerializeElement(children[2], "  ", string.Empty, "\n"));

        Assert.Equal("a&lt;b&amp;c&gt;", XmlTextWriter.EscapeText("a<b&c>"));
        Assert.Equal("&quot;q&quot; &apos;s&apos; &lt;&amp;&gt;", XmlTextWriter.EscapeAttribute("\"q\" 's' <&>"));

        var synthetic = new XmlElementNode("N", [new XmlAttributeNode("Value", "a\"b")], [], 0, 0, 0, 0, isSelfClosing: true);
        Assert.Equal("<N Value=\"a&quot;b\"/>", XmlTextWriter.SerializeElement(synthetic, "  ", string.Empty, "\n"));
    }
}
