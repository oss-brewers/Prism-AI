namespace Prism.Agents.Guardrails;

/// <summary>What a guardrail judges (design 06, section 9).</summary>
public enum GuardrailStage
{
    /// <summary>A run's input, before the first step.</summary>
    Input,

    /// <summary>A tool call, at screening.</summary>
    ToolCall,

    /// <summary>A run's final answer.</summary>
    Output,
}
