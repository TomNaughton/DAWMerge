using System.Text;
using ConflictResolutionEngine.Native.Text;

namespace ConflictResolutionEngine.Tests.Native;

public sealed class PseudoRandomRoundTripTests
{
    private const int Iterations = 200;

    [Fact]
    public void RandomXmlDocuments_RoundTripByteIdentically()
    {
        var random = new Random(20261226);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var xml = GenerateXml(random);

            var document = LosslessXmlParser.Parse(xml, "fuzz:xml");

            Assert.Equal(xml, document.Text);
            Assert.Equal(xml, Encoding.UTF8.GetString(document.Encode()));
        }
    }

    [Fact]
    public void RandomChunkDocuments_RoundTripByteIdentically()
    {
        var random = new Random(20261226);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var text = GenerateRpp(random);

            var document = LosslessChunkParser.Parse(text, "fuzz:rpp");

            Assert.Equal(text, document.Text);
            Assert.Equal(text, Encoding.UTF8.GetString(document.Encode()));
        }
    }

    [Fact]
    public void RandomZipArchives_RoundTripEntryContentsAndDeterminism()
    {
        var random = new Random(20261226);
        for (var iteration = 0; iteration < 50; iteration++)
        {
            var document = new ZipProjectDocument([]);
            var count = random.Next(1, 5);
            for (var index = 0; index < count; index++)
            {
                var content = new byte[random.Next(0, 200)];
                random.NextBytes(content);
                document = document.AddEntry($"dir/data{index}.bin", content);
            }

            var encoded = document.Encode();
            Assert.Equal(encoded, document.Encode());

            var decoded = ZipProjectDocument.Decode(encoded);
            Assert.Equal(count, decoded.Entries.Count);
            for (var index = 0; index < count; index++)
            {
                Assert.Equal(document.Entries[index].Name, decoded.Entries[index].Name);
                Assert.Equal(document.Entries[index].Bytes, decoded.Entries[index].Bytes);
            }
        }
    }

    private static string GenerateXml(Random random)
    {
        var builder = new StringBuilder();
        var newLine = random.Next(3) == 0 ? "\r\n" : "\n";
        if (random.Next(4) == 0)
        {
            builder.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        }

        if (random.Next(5) == 0)
        {
            builder.Append("<!-- prolog -->");
        }

        builder.Append(newLine);
        WriteElement(builder, random, "Root", depth: 0, newLine, maxDepth: 3);
        builder.Append(newLine);
        return builder.ToString();
    }

    private static void WriteElement(
        StringBuilder builder,
        Random random,
        string name,
        int depth,
        string newLine,
        int maxDepth)
    {
        builder.Append('<').Append(name);
        var attributeCount = random.Next(4);
        for (var index = 0; index < attributeCount; index++)
        {
            var quote = random.Next(2) == 0 ? '"' : '\'';
            builder.Append(" a").Append(index).Append('=').Append(quote).Append(RandomAttributeText(random)).Append(quote);
        }

        var childCount = depth >= maxDepth ? 0 : random.Next(5);
        if (childCount == 0 && random.Next(2) == 0)
        {
            builder.Append(random.Next(2) == 0 ? "/>" : "></" + name + ">");
            return;
        }

        builder.Append('>');
        if (childCount == 0)
        {
            builder.Append(RandomText(random));
        }

        for (var index = 0; index < childCount; index++)
        {
            switch (random.Next(6))
            {
                case 0:
                    builder.Append(newLine).Append("  <!-- comment ").Append(index).Append(" -->");
                    break;
                case 1:
                    builder.Append(newLine).Append("  <![CDATA[raw <").Append(index).Append("> & stuff]]>");
                    break;
                case 2:
                    builder.Append(newLine).Append("  ").Append(RandomText(random));
                    break;
                case 3:
                    builder.Append(newLine).Append("  <?pi data").Append(index).Append("?>");
                    break;
                default:
                    builder.Append(newLine).Append("  ");
                    WriteElement(builder, random, "E" + index, depth + 1, newLine, maxDepth);
                    break;
            }
        }

        builder.Append(newLine).Append("</").Append(name).Append('>');
    }

    private static string RandomAttributeText(Random random)
    {
        string[] options =
        [
            "value",
            "a &amp; b",
            "&#65;&#x42;",
            "two words",
            string.Empty,
            "line\ttab",
        ];
        return options[random.Next(options.Length)];
    }

    private static string RandomText(Random random)
    {
        string[] options =
        [
            "plain text",
            "a &amp; b",
            "&lt;not markup&gt;",
            "&#65;",
            "  padded  ",
            "plus > sign",
        ];
        return options[random.Next(options.Length)];
    }

    private static string GenerateRpp(Random random)
    {
        var builder = new StringBuilder();
        if (random.Next(4) == 0)
        {
            builder.Append('\uFEFF');
        }

        var newLine = random.Next(3) == 0 ? "\r\n" : "\n";
        if (random.Next(2) == 0)
        {
            builder.Append("RIPPLE ").Append(random.Next(2)).Append(newLine);
        }

        WriteChunk(builder, random, maxDepth: random.Next(3) + 1, newLine, depth: 0);
        return builder.ToString();
    }

    private static void WriteChunk(StringBuilder builder, Random random, int maxDepth, string newLine, int depth)
    {
        builder.Append(new string(' ', depth * 2))
            .Append("<CHUNK").Append(depth).Append(" p").Append(random.Next(100));
        if (depth == 1 && random.Next(3) == 0)
        {
            builder.Append(" \"quoted value\"");
        }

        if (random.Next(5) == 0)
        {
            builder.Append(random.Next(2) == 0 ? " <" : " +");
        }

        builder.Append(newLine);

        var children = random.Next(5);
        for (var index = 0; index < children; index++)
        {
            var indent = new string(' ', (depth + 1) * 2);
            switch (random.Next(7))
            {
                case 0:
                    builder.Append(indent).Append("TOKEN").Append(index).Append(' ').Append(random.Next(1000)).Append(newLine);
                    break;
                case 1:
                    builder.Append(indent).Append("QTOKEN \"quoted ").Append(index).Append("\" `back \"tick\" ")
                        .Append(index).Append('`').Append(newLine);
                    break;
                case 2:
                    builder.Append(indent).Append("EMPTY \"\" \"\" raw").Append(newLine);
                    break;
                case 3:
                    builder.Append(indent).Append("cGF5bG9hZA==/+==").Append(newLine);
                    break;
                case 4:
                    builder.Append(indent).Append("noise_base64+").Append(newLine);
                    break;
                case 5:
                    builder.Append(newLine);
                    break;
                default:
                    if (depth < maxDepth)
                    {
                        WriteChunk(builder, random, maxDepth, newLine, depth + 1);
                    }
                    else
                    {
                        builder.Append(indent).Append("LEAF").Append(depth).Append(newLine);
                    }

                    break;
            }
        }

        builder.Append(new string(' ', depth * 2)).Append('>').Append(newLine);
    }
}
