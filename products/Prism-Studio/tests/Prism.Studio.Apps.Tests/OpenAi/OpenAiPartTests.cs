using System.Text;
using System.Text.Json;
using Prism.Studio.Apps.OpenAi;

namespace Prism.Studio.Apps.Tests.OpenAi;

/// <summary>T9.5: the parts of a request of the OpenAI form read (L07, section 9): a file's media type from its name when its data is bare base64, an
/// image's name from its media type, and the refusals of a message or an input item that is not the form's: a user's message without text or
/// content, a file without data, a data URL that is not base64, a conversation of OpenAI's, a visitor's identifier too long, and a last item that is
/// not the user's.</summary>
[Trait("Category", "Unit")]
public sealed class OpenAiPartTests
{
    private static readonly string Bytes = Convert.ToBase64String(Encoding.UTF8.GetBytes("content"));

    private static Result<OpenAiTurn> Chat(string json) => OpenAiRequests.ReadChat(JsonElement.Parse(json));

    private static Result<OpenAiTurn> Responses(string json) => OpenAiRequests.ReadResponses(JsonElement.Parse(json));

    private static string FileMessage(string part) => $$$"""{"model":"app/a","messages":[{"role":"user","content":[{{{part}}}]}]}""";

    public static TheoryData<string, string> Names => new()
    {
        { "report.pdf", "application/pdf" },
        { "notes.TXT", "text/plain" },
        { "readme.md", "text/markdown" },
        { "orders.csv", "text/csv" },
        { "data.json", "application/json" },
        { "chart.png", "image/png" },
        { "photo.jpg", "image/jpeg" },
        { "photo.jpeg", "image/jpeg" },
        { "anim.gif", "image/gif" },
        { "shot.webp", "image/webp" },
        { "letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
        { "sheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        { "deck.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation" },
        { "archive.7z", "application/octet-stream" },
        { "no-extension", "application/octet-stream" },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void A_files_media_type_is_known_by_its_name_when_its_data_is_bare_base64(string name, string mediaType)
    {
        var turn = Chat(FileMessage($$$"""{"type":"file","file":{"filename":"C:\\Users\\ana\\{{{name}}}","file_data":"{{{Bytes}}}"}}""")).Value;

        var file = turn.Files.Should().ContainSingle().Subject;
        (file.Name, file.MediaType, Encoding.UTF8.GetString(file.Content)).Should().Be((name, mediaType, "content"));
    }

    [Theory]
    [InlineData("image/png", "image-1.png")]
    [InlineData("image/JPEG", "image-1.jpg")]
    [InlineData("image/gif", "image-1.gif")]
    [InlineData("image/webp", "image-1.webp")]
    [InlineData("image/svg+xml", "image-1")]
    [InlineData("", "image-1")]
    public void An_images_name_follows_its_media_type(string mediaType, string name)
    {
        var turn = Chat(FileMessage($$"""{"type":"image_url","image_url":"data:{{mediaType}};base64,{{Bytes}}"},{"type":"text","text":"What is it?"}""")).Value;

        var image = turn.Files.Should().ContainSingle().Subject;
        image.Name.Should().Be(name);
        image.MediaType.Should().Be(mediaType.Length == 0 ? "application/octet-stream" : mediaType.ToLowerInvariant());
        turn.Text.Should().Be("What is it?");
    }

    [Fact]
    public void A_file_part_of_the_responses_form_holds_its_fields_itself_and_is_named_when_it_has_no_name()
    {
        var turn = Responses($$$"""{"model":"app/a","input":[{"role":"user","content":[{"type":"input_file","file_data":"data:text/plain;base64,{{{Bytes}}}"}]}]}""").Value;

        var file = turn.Files.Should().ContainSingle().Subject;
        (file.Name, file.MediaType).Should().Be(("file-1", "text/plain"));
        turn.Text.Should().BeEmpty("a message of a file alone is a turn");
    }

    public static TheoryData<string, string> RefusedChats => new()
    {
        { """{"model":"app/a","messages":[{"role":"user"}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":null}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":7}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":"   "}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"system","content":"Only rules."}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"user":"{{LONG}}"}""", "user" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"file","file":{"filename":"a.pdf"}}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"file","file":{"filename":"a.pdf","file_data":"not base64!"}}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png,raw"}}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png;base64"}}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"data:image/png;base64,"}}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url","image_url":7}]}]}""", "messages" },
        { """{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url"}]}]}""", "messages" },
    };

    [Theory]
    [MemberData(nameof(RefusedChats))]
    public void A_chat_message_that_is_not_the_forms_is_refused_naming_its_field(string json, string field)
    {
        var refused = Chat(json.Replace("{{LONG}}", new string('v', 201), StringComparison.Ordinal));

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Fields.Single().Field.Should().Be(field);
    }

    public static TheoryData<string, string> RefusedResponses => new()
    {
        { """{"model":"app/a","input":"Hi","conversation":"conv_1"}""", "conversation" },
        { """{"model":"app/a","input":[{"role":"system","content":"Rules."},{"role":"developer","content":"More."},{"role":"system","content":"Again."}]}""", "input" },
        { """{"model":"app/a","input":[{"role":"user","content":"Hi"},{"role":"assistant","content":"Hello."}]}""", "input" },
        { """{"model":"app/a","input":[{"role":"tool","content":"42"}]}""", "input" },
        { """{"model":"app/a","input":[{"role":"user","content":[{"type":"input_file","file_id":"file-1"}]}]}""", "messages" },
    };

    [Theory]
    [MemberData(nameof(RefusedResponses))]
    public void A_responses_input_that_is_not_the_forms_is_refused_naming_its_field(string json, string field)
    {
        var refused = Responses(json);

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Fields.Single().Field.Should().Be(field);
    }

    [Fact]
    public void Earlier_input_items_are_the_history_and_system_items_are_named_once_as_ignored()
    {
        var turn = Responses("""
            {"model":"app/a","conversation":null,"input":[{"role":"system","content":"Rules."},{"role":"system","content":"More rules."},
             {"type":"message","role":"assistant","content":[{"type":"output_text","text":"Hello."}]},{"role":"user","content":[{"type":"input_text","text":"Hi"}]}]}
            """).Value;

        turn.History.Select(t => (t.Role, t.Text)).Should().Equal(("assistant", "Hello."));
        turn.Ignored.Should().Equal("system");
        turn.Text.Should().Be("Hi");
    }

    [Fact]
    public void A_messages_text_is_its_string_or_its_text_parts_and_nothing_else_has_text()
    {
        OpenAiRequests.Content(JsonElement.Parse("""{"content":"Plain."}""")).Should().Be("Plain.");
        OpenAiRequests.Content(JsonElement.Parse("""{"content":[{"type":"input_text","text":"A"},{"type":"input_image"},{"type":"output_text","text":"B"}]}""")).Should().Be("AB");
        OpenAiRequests.Content(JsonElement.Parse("""{"content":7}""")).Should().BeNull();
        OpenAiRequests.Content(JsonElement.Parse("""{"role":"user"}""")).Should().BeNull();
        OpenAiRequests.Content(JsonElement.Parse("""["not a message"]""")).Should().BeNull();
        OpenAiRequests.SlugOf("app/" + new string('s', 101)).Should().BeNull();
        OpenAiRequests.SlugOf("app/").Should().BeNull();
    }
}
