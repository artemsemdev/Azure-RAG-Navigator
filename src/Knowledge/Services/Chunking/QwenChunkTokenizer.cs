using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;

namespace RAGNavigator.Knowledge.Services.Chunking;

public static class QwenChunkTokenizer
{
    private const string ExpectedSha256 = "def76fb086971c7867b829c23a26261e38d9d74e02139253b38aeb9df8b4b50a";

    public static Tokenizer Load(string path)
    {
        using var source = File.OpenRead(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(source)), ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The tokenizer does not match the pinned Qwen3 embedding revision.");

        source.Position = 0;
        using var document = JsonDocument.Parse(source);
        var root = document.RootElement;
        var model = root.GetProperty("model");
        var pattern = root.GetProperty("pre_tokenizer").GetProperty("pretokenizers")[0]
            .GetProperty("pattern").GetProperty("Regex").GetString()!;
        var special = root.GetProperty("added_tokens").EnumerateArray().Where(token => token.GetProperty("special").GetBoolean())
            .ToDictionary(token => token.GetProperty("content").GetString()!, token => token.GetProperty("id").GetInt32(), StringComparer.Ordinal);

        // Qwen ranks are byte-pair ranks expressed using the GPT-2 byte alphabet.
        var alphabet = ByteAlphabet();
        using var ranks = new MemoryStream();
        using (var writer = new StreamWriter(ranks, new UTF8Encoding(false), leaveOpen: true))
        {
            foreach (var token in model.GetProperty("vocab").EnumerateObject())
            {
                var bytes = token.Name.Select(character => alphabet[character]).ToArray();
                writer.Write(Convert.ToBase64String(bytes));
                writer.Write(' ');
                writer.WriteLine(token.Value.GetInt32().ToString(CultureInfo.InvariantCulture));
            }
        }

        ranks.Position = 0;
        return TiktokenTokenizer.Create(ranks, new RegexPreTokenizer(
            new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), special), normalizer: null, special);
    }

    private static Dictionary<char, byte> ByteAlphabet()
    {
        var map = new Dictionary<char, byte>(256);
        var extra = 256;
        for (var value = 0; value < 256; value++)
        {
            var encoded = value is >= 33 and <= 126 or >= 161 and <= 172 or >= 174 and <= 255 ? value : extra++;
            map.Add((char)encoded, (byte)value);
        }

        return map;
    }
}
