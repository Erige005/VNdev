namespace VNdev.Core.Model;

/// <summary>
/// Những gì người chơi đã mở khoá qua mọi lần chơi.
/// </summary>
/// <remarks>
/// Tách khỏi <see cref="SaveGame"/>: tải một bản lưu cũ không được làm mất kết
/// thúc đã đạt sau bản lưu đó.
/// </remarks>
public sealed class PlayerProgress
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>Khoá là chương/node, giá trị là lần đầu đạt được.</summary>
    /// <remarks>Phải kèm chương vì id node chỉ duy nhất trong một chương.</remarks>
    public Dictionary<string, DateTimeOffset> Endings { get; set; } = new();

    private static string KeyOf(string graph, string node) => $"{graph}/{node}";

    public bool Has(string graph, string node) => Endings.ContainsKey(KeyOf(graph, node));

    /// <summary>Trả true nếu đây là lần đầu đạt kết thúc này.</summary>
    public bool Unlock(string graph, string node, DateTimeOffset at) => Endings.TryAdd(KeyOf(graph, node), at);

    /// <summary>
    /// Mọi kết thúc của dự án theo thứ tự chương, kèm đã đạt hay chưa.
    /// </summary>
    /// <remarks>
    /// Liệt kê từ dự án chứ không từ bản ghi tiến độ: kết thúc tác giả đã xoá thì
    /// tự biến mất, kết thúc mới thêm thì hiện ra ở dạng chưa mở.
    /// </remarks>
    public List<EndingEntry> ListEndings(Io.LoadedProject loaded)
    {
        var result = new List<EndingEntry>();
        foreach (var graphId in loaded.Project.Graphs)
        {
            if (!loaded.Graphs.TryGetValue(graphId, out var graph)) continue;
            foreach (var ending in graph.Nodes.OfType<EndingNode>())
            {
                result.Add(new EndingEntry(graphId, ending, Has(graphId, ending.Id)));
            }
        }
        return result;
    }

    /// <summary>Ảnh CG của các kết thúc. Nhiều kết thúc chung một ảnh thì chỉ hiện một lần, đạt một cái là mở.</summary>
    public List<CgEntry> ListCgs(Io.LoadedProject loaded)
        => ListEndings(loaded)
            .Where(e => !string.IsNullOrEmpty(e.Ending.Cg))
            .GroupBy(e => e.Ending.Cg!)
            .Select(g => new CgEntry(g.Key, g.Any(e => e.Unlocked)))
            .ToList();
}

public sealed record EndingEntry(string Graph, EndingNode Ending, bool Unlocked);

public sealed record CgEntry(string Src, bool Unlocked);
