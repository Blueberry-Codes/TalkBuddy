using System.Text.Json.Nodes;

namespace TalkBuddy.Models;

public record ToolDefinition(
    string     Name,
    string     Description,
    JsonObject ParametersSchema
);
