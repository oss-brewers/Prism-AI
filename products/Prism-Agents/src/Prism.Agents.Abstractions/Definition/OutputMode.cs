namespace Prism.Agents;

/// <summary>How structured output is asked for (design 04, section 9.1; AGT-7).</summary>
public enum OutputMode
{
    /// <summary>The request carries the schema, through <c>ChatResponseFormat.ForJsonSchema</c>; the model must declare structured output.</summary>
    Native,

    /// <summary>The schema is put into the instructions, and any model can be used. The answer is validated and repaired in both modes.</summary>
    Validated,
}
