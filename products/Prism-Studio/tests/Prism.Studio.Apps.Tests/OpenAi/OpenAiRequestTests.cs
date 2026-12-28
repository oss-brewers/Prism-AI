using System.Text.Json;
using Prism.Studio.Apps.OpenAi;

namespace Prism.Studio.Apps.Tests.OpenAi;

/// <summary>T9.5, adapted from Prism-RAG's OpenAI-compatible routes' tests: a request of the OpenAI form read (L07, section 9): the app its model
/// names, the last user message with its parts, the earlier messages as the history, the extension fields, sampling fields ignored, and every
/// refusal naming its field.</summary>
[Trait("Category", "Unit")]
public sealed class OpenAiRequestTests
{
    private static Result<OpenAiTurn> Chat(string json) => OpenAiRequests.ReadChat(JsonElement.Parse(json));

    private static Result<OpenAiTurn> Responses(string json) => OpenAiRequests.ReadResponses(JsonElement.Parse(json));

    [Fact]
    public void A_chat_request_is_the_app_the_last_user_message_and_the_history_before_it()
    {
        var turn = Chat("""
            {"model":"app/support","stream":true,"user":"v-1","session":"new","include_reasoning":true,"citations":"none","temperature":0.2,
             "messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"Order A-7"},{"role":"assistant","content":[{"type":"text","text":"Noted."}]},
                         {"role":"user","content":[{"type":"text","text":"Where "},{"type":"text","text":"is it?"}]}]}
            """).Value;

        turn.Slug.Should().Be("support");
        turn.Model.Should().Be("app/support");
        turn.Text.Should().Be("Where is it?");
        turn.History.Select(t => (t.Role, t.Text)).Should().Equal(("user", "Order A-7"), ("assistant", "Noted."));
        turn.Stream.Should().BeTrue();
        turn.User.Should().Be("v-1");
        turn.Session.Should().Be("new");
        turn.IncludeReasoning.Should().BeTrue();
        turn.InlineCitations.Should().BeFalse();
        turn.Ignored.Should().Equal("temperature", "system");
    }

    [Theory]
    [InlineData("""{"model":"gpt-5","messages":[{"role":"user","content":"Hi"}]}""", "model", "model_not_found")]
    [InlineData("""{"messages":[{"role":"user","content":"Hi"}]}""", "model", "model_not_found")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"tools":[{"type":"function"}]}""", "tools", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"tool_choice":"auto"}""", "tool_choice", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"conversation_id":"x"}""", "conversation_id", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"n":2}""", "n", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[]}""", "messages", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"assistant","content":"Hi"}]}""", "messages", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"tool","content":"42","tool_call_id":"c"},{"role":"user","content":"Hi"}]}""", "messages", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"session":"yesterday"}""", "session", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"citations":"footnotes"}""", "citations", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":[{"type":"image_url","image_url":{"url":"https://example.com/a.png"}}]}]}""", "messages", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":[{"type":"file","file":{"file_id":"file-1"}}]}]}""", "messages", "studio.validation")]
    [InlineData("""{"model":"app/a","messages":[{"role":"user","content":[{"type":"input_audio","input_audio":{}}]}]}""", "messages", "studio.validation")]
    [InlineData("""[1]""", "body", "studio.validation")]
    public void A_refused_request_names_its_field_and_code(string json, string field, string code)
    {
        var refused = Chat(json);

        refused.IsFailure.Should().BeTrue();
        refused.Error!.Code.Should().Be(code);
        refused.Error.Fields.Single().Field.Should().Be(field);
    }

    [Fact]
    public void Empty_tools_and_a_null_tool_choice_are_what_a_client_sends_without_tools_and_are_taken()
    {
        Chat("""{"model":"app/a","messages":[{"role":"user","content":"Hi"}],"tools":[],"tool_choice":null}""").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Image_and_file_parts_of_the_last_message_are_its_files()
    {
        var png = Convert.ToBase64String([1, 2, 3]);
        var turn = Chat($$$"""
            {"model":"app/a","messages":[{"role":"user","content":[{"type":"text","text":"See"},{"type":"image_url","image_url":{"url":"data:image/png;base64,{{{png}}}"}},
              {"type":"file","file":{"filename":"c:\\docs\\terms.pdf","file_data":"data:application/pdf;base64,{{{png}}}"}},{"type":"file","file":{"filename":"notes.txt","file_data":"{{{png}}}"}}]}]}
            """).Value;

        turn.Files.Select(f => (f.Name, f.MediaType)).Should().Equal(("image-1.png", "image/png"), ("terms.pdf", "application/pdf"), ("notes.txt", "text/plain"));
        turn.Files[0].Content.Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData("""{"model":"app/a","input":"Hi"}""", "Hi")]
    [InlineData("""{"model":"app/a","input":[{"role":"user","content":"Hi"}]}""", "Hi")]
    [InlineData("""{"model":"app/a","input":[{"type":"message","role":"user","content":[{"type":"input_text","text":"Hi "},{"type":"input_text","text":"there"}]}]}""", "Hi there")]
    [InlineData("""{"model":"app/a","input":[{"role":"assistant","content":"Hi"}]}""", null)]
    [InlineData("""{"model":"app/a","input":"  "}""", null)]
    [InlineData("""{"model":"app/a","input":[]}""", null)]
    [InlineData("""{"model":"app/a"}""", null)]
    [InlineData("""{"model":"app/a","input":[{"type":"function_call_output","call_id":"c","output":"42"},{"role":"user","content":"Hi"}]}""", null)]
    [InlineData("""{"model":"app/a","input":"Hi","previous_response_id":"resp_1"}""", null)]
    public void A_responses_input_is_the_text_or_the_last_users_message(string json, string? text)
    {
        var turn = Responses(json);

        (turn.IsSuccess ? turn.Value.Text : null).Should().Be(text);
    }

    [Fact]
    public void Instructions_and_sampling_fields_of_a_response_are_ignored_and_named()
    {
        Responses("""{"model":"app/a","input":"Hi","instructions":"Be brief.","max_output_tokens":5}""").Value.Ignored.Should().Equal("instructions", "max_output_tokens");
    }
}
