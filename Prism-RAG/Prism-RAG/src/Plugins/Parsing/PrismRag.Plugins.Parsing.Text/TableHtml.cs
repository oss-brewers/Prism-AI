using System.Globalization;
using System.Net;
using System.Text;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Parsing.Text;

/// <summary>The HTML of a table of cells, which keeps merged cells as <c>rowspan</c> and <c>colspan</c> and header cells as <c>th</c>.</summary>
public static class TableHtml
{
    /// <summary>The HTML of the cells, row by row and column by column.</summary>
    public static string Of(IEnumerable<TableCell> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var html = new StringBuilder("<table>");
        foreach (var row in cells.GroupBy(cell => cell.Row).OrderBy(group => group.Key))
        {
            html.Append("<tr>");
            foreach (var cell in row.OrderBy(cell => cell.Column))
            {
                var tag = cell.IsHeader ? "th" : "td";
                html.Append('<').Append(tag);
                if (cell.RowSpan > 1)
                {
                    html.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                }

                if (cell.ColumnSpan > 1)
                {
                    html.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                }

                html.Append('>').Append(WebUtility.HtmlEncode(cell.Text)).Append("</").Append(tag).Append('>');
            }

            html.Append("</tr>");
        }

        return html.Append("</table>").ToString();
    }
}
