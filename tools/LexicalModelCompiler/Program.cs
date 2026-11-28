using System.IO.Compression;
using System.Text;
using System.Text.Json;
using JiebaNet.Segmenter;

if (args.Length != 2) throw new ArgumentException("Expected WordNet resource and output directories.");
Directory.CreateDirectory(args[1]);
CompileWordNet(args[0], Path.Combine(args[1], "wordnet-v1.bin"));
CompileJieba(Path.Combine(args[1], "jieba-v1.bin"));
WriteManifest(args[0], args[1]);

static void CompileWordNet(string resources, string output)
{
    using var writer = new BinaryWriter(File.Create(output));
    writer.Write("WNT1"u8);
    foreach (var pos in new[] { "verb", "noun", "adj", "adv" })
    {
        using var index = OpenGzip(Path.Combine(resources, $"index.{pos}.gz"));
        var words = new SortedSet<string>(StringComparer.Ordinal);
        while (index.ReadLine() is { } line)
        {
            if (line.Length == 0 || char.IsWhiteSpace(line[0])) continue;
            int space = line.IndexOf(' ');
            if (space > 0) words.Add(line[..space]);
        }
        var ids = words.Select((word, i) => (word, i)).ToDictionary(item => item.word, item => item.i, StringComparer.Ordinal);
        using var exceptions = OpenGzip(Path.Combine(resources, $"{pos}.exc.gz"));
        var resolved = new SortedDictionary<string, int>(StringComparer.Ordinal);
        while (exceptions.ReadLine() is { } line)
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2) continue;
            // The last definition wins. Keep the first base present in this POS, in file order.
            resolved.Remove(fields[0]);
            for (int i = 1; i < fields.Length; i++)
                if (ids.TryGetValue(fields[i], out var id))
                {
                    resolved[fields[0]] = id;
                    break;
                }
        }
        WriteStringTable(writer, words);
        WriteStringTable(writer, resolved.Keys);
        foreach (var id in resolved.Values) writer.Write(id);
    }
}

static StreamReader OpenGzip(string path) => new(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));

static void WriteStringTable(BinaryWriter writer, ICollection<string> strings)
{
    writer.Write(strings.Count);
    using var bytes = new MemoryStream();
    var offsets = new int[strings.Count + 1];
    int i = 0;
    foreach (var text in strings)
    {
        // All WordNet 3.0 keys are ASCII. Assert this so ordinal and UTF-8 lookup order agree.
        if (!text.All(char.IsAscii)) throw new InvalidDataException("Unexpected non-ASCII WordNet key.");
        bytes.Write(Encoding.UTF8.GetBytes(text));
        offsets[++i] = checked((int)bytes.Length);
    }
    writer.Write(checked((int)bytes.Length));
    foreach (var start in offsets) writer.Write(start);
    writer.Write(bytes.GetBuffer(), 0, checked((int)bytes.Length));
}

static void CompileJieba(string output)
{
    using var archiveStream = typeof(JiebaSegmenter).Assembly.GetManifestResourceStream("Resources.zip")
        ?? throw new InvalidDataException("Missing embedded Jieba resources.");
    using var archive = new ZipArchive(archiveStream);
    Stream Resource(string name) => (archive.GetEntry(name) ?? throw new InvalidDataException(name)).Open();
    var root = new TrieNode();
    ulong total = 0;
    using (var dictionary = new StreamReader(Resource("dict.txt")))
    {
        while (dictionary.ReadLine() is { } line)
        {
            var fields = line.Split(' ');
            if (fields.Length < 2) continue;
            uint frequency = uint.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture);
            total = checked(total + frequency);
            // Other characters don't enter the Faithlife Han-run DAG, but count in its probability denominator.
            if (!fields[0].All(c => c is >= '\u4e00' and <= '\u9fd5')) continue;
            var node = root;
            foreach (char unit in fields[0])
            {
                var children = node.Children ??= new Dictionary<char, TrieNode>();
                if (!children.TryGetValue(unit, out var next)) children.Add(unit, next = new());
                node = next;
            }
            node.Frequency = frequency;
        }
    }
    if (total == 0) throw new InvalidDataException("Empty Jieba dictionary.");
    var rootChildren = new uint[0x9fd5 - 0x4e00 + 1];
    var nodes = new List<TrieNode> { root };
    var labels = new List<ushort>();
    var starts = new List<int>();
    for (int parent = 0; parent < nodes.Count; parent++)
    {
        starts.Add(labels.Count);
        if (nodes[parent].Children is not { } children) continue;
        foreach (var (unit, child) in children.OrderBy(pair => pair.Key))
        {
            if (parent == 0) rootChildren[unit - 0x4e00] = checked((uint)nodes.Count);
            nodes.Add(child);
            labels.Add(unit);
        }
        nodes[parent].Children = null;
    }
    starts.Add(labels.Count);
    using var writer = new BinaryWriter(File.Create(output));
    writer.Write("JBA1"u8);
    writer.Write(nodes.Count);
    foreach (var child in rootChildren) writer.Write(child);
    foreach (int start in starts) writer.Write(start);
    foreach (ushort label in labels) writer.Write(label);
    double totalLog = Math.Log(total);
    var weights = new Dictionary<uint, double> { [0] = double.NaN };
    foreach (var node in nodes)
    {
        if (!weights.TryGetValue(node.Frequency, out var score))
            weights.Add(node.Frequency, score = Math.Log(node.Frequency) - totalLog);
        writer.Write(score);
    }
    writer.Write(-totalLog);
    const string states = "BMES";
    var probabilities = new double[4 * 65536 + 16];
    Array.Fill(probabilities, -3.14e100);
    using (var stream = Resource("prob_emit.json"))
    using (var model = JsonDocument.Parse(stream))
        foreach (var state in model.RootElement.EnumerateObject())
            foreach (var symbol in state.Value.EnumerateObject())
                probabilities[states.IndexOf(state.Name[0]) * 65536 + symbol.Name[0]] = symbol.Value.GetDouble();
    using (var stream = Resource("prob_trans.json"))
    using (var model = JsonDocument.Parse(stream))
        foreach (var from in model.RootElement.EnumerateObject())
            foreach (var to in from.Value.EnumerateObject())
                probabilities[4 * 65536 + states.IndexOf(from.Name[0]) * 4 + states.IndexOf(to.Name[0])] = to.Value.GetDouble();
    foreach (double probability in probabilities) writer.Write(probability);
}


// This fingerprint only detects stale generated inputs. Artifact integrity is verified separately by SHA-256.
static void WriteManifest(string resources, string output)
{
    string root = Path.GetFullPath(Path.Combine(resources, "../../../.."));
    ulong signature = 14695981039346656037UL;
    foreach (string path in File.ReadAllLines(Path.Combine(root, "native/models/inputs.txt")))
    {
        if (path.Length == 0) continue;
        signature = Append(signature, Encoding.UTF8.GetBytes(path + "\0"));
        var absolute = Path.Combine(root, path);
        byte[] bytes = path.EndsWith(".gz", StringComparison.Ordinal) ? File.ReadAllBytes(absolute)
            : Encoding.UTF8.GetBytes(File.ReadAllText(absolute).Replace("\r\n", "\n"));
        signature = Append(signature, bytes);
    }
    ulong HashModel(string name) => Append(14695981039346656037UL, File.ReadAllBytes(Path.Combine(output, name)));
    File.WriteAllText(Path.Combine(output, "manifest.txt"),
        $"FCA1 {signature:x16} {HashModel("jieba-v1.bin"):x16} {HashModel("wordnet-v1.bin"):x16}\n");
}

static ulong Append(ulong value, byte[] bytes)
{
    foreach (byte b in bytes) value = unchecked((value ^ b) * 1099511628211UL);
    return value;
}

sealed class TrieNode
{
    public uint Frequency;
    public Dictionary<char, TrieNode>? Children;
}
