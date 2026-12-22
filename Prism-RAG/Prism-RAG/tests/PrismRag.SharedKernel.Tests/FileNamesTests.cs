namespace PrismRag.SharedKernel.Tests;

public class FileNamesTests
{
    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("reports/2024/q1.pdf", "q1.pdf")]
    [InlineData("../../../etc/passwd.txt", "passwd.txt")]
    [InlineData("/absolute/path.txt", "path.txt")]
    [InlineData("..\\..\\windows\\win.ini.txt", "win.ini.txt")]
    [InlineData("C:\\Users\\dana\\notes.md", "notes.md")]
    [InlineData("mixed/one\\two.txt", "two.txt")]
    [InlineData("mixed\\one/two.txt", "two.txt")]
    [InlineData("folder/", "")]
    [InlineData("folder\\", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void WithoutPath__gives_the_last_part__whichever_system_wrote_the_name(string? name, string expected)
    {
        FileNames.WithoutPath(name).Should().Be(expected);
    }
}
