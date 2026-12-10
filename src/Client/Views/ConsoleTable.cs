using System.Globalization;
using System.Text;

namespace InventorySystem.Client.Views;

/// <summary>
/// Vẽ bảng văn bản đơn giản bằng ký tự ASCII (+, -, |) để hiển thị đúng trên mọi console.
/// Độ rộng cột tính theo số ký tự hiển thị (text element) sau khi chuẩn hoá Unicode NFC,
/// nên chuỗi tiếng Việt có dấu (kể cả dạng tổ hợp) vẫn thẳng cột.
/// </summary>
public sealed class ConsoleTable
{
    private readonly string[] headers;
    private readonly bool[] alignRight;
    private readonly List<string[]> rows = [];

    public ConsoleTable(params (string Header, bool AlignRight)[] columns)
    {
        if (columns.Length == 0) throw new ArgumentException("Bảng phải có ít nhất một cột.", nameof(columns));
        headers = columns.Select(c => Normalize(c.Header)).ToArray();
        alignRight = columns.Select(c => c.AlignRight).ToArray();
    }

    public int RowCount => rows.Count;

    public void AddRow(params object?[] cells)
    {
        if (cells.Length != headers.Length)
        {
            throw new ArgumentException($"Dòng có {cells.Length} ô, bảng có {headers.Length} cột.", nameof(cells));
        }

        rows.Add(cells.Select(c => Normalize(Convert.ToString(c, CultureInfo.CurrentCulture) ?? "")).ToArray());
    }

    public void Write(TextWriter writer)
    {
        var widths = headers.Select(DisplayWidth).ToArray();
        foreach (var row in rows)
        {
            for (var i = 0; i < row.Length; i++)
            {
                widths[i] = Math.Max(widths[i], DisplayWidth(row[i]));
            }
        }

        var border = "+" + string.Join("+", widths.Select(w => new string('-', w + 2))) + "+";
        writer.WriteLine(border);
        writer.WriteLine(FormatRow(headers, widths));
        writer.WriteLine(border);
        foreach (var row in rows)
        {
            writer.WriteLine(FormatRow(row, widths));
        }

        writer.WriteLine(border);
    }

    private string FormatRow(string[] cells, int[] widths)
    {
        var sb = new StringBuilder("|");
        for (var i = 0; i < cells.Length; i++)
        {
            var padding = new string(' ', widths[i] - DisplayWidth(cells[i]));
            // Cột số căn phải cho dễ so sánh, các cột còn lại căn trái.
            var text = alignRight[i] ? padding + cells[i] : cells[i] + padding;
            sb.Append(' ').Append(text).Append(" |");
        }

        return sb.ToString();
    }

    private static string Normalize(string value) =>
        value.Replace('\r', ' ').Replace('\n', ' ').Normalize(NormalizationForm.FormC);

    private static int DisplayWidth(string value) => new StringInfo(value).LengthInTextElements;
}
