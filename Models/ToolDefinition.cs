using System.Text.Json.Nodes;

namespace TalkBuddy.Models;

/// <summary>
/// Tier gates which tools a model sees. 1 = Basic (core ~8, safest for small models),
/// 2 = Standard (+file/document editing), 3 = Full (+structural file ops, open_file).
/// See <see cref="TalkBuddy.Services.ToolTiering"/> for how a model's active tier is resolved.
/// </summary>
public record ToolDefinition(
    string     Name,
    string     Description,
    JsonObject ParametersSchema,
    int        Tier = 1
);
