using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Quasar.Plugin.Abstractions.Companion;
using Quasar.Plugin.Abstractions.Operations;
using Quasar.Plugin.Abstractions.Security;
using Quasar.Plugin.Abstractions.Servers;
using static QuasarAssistant.GridBackups.GridBackupsTools;

namespace QuasarAssistant.Jail;

/// <summary>
/// <c>my.jail.release</c>: lets the asking player out of the Octahedron police jail (SE-2113), the fallback for a
/// player who can't get out with the cell's code. With <c>prisoner</c> it asks to let out someone else, which the
/// server allows for the prisoner's faction and the players they attacked. The Octahedron server plugin serves the
/// companion request <c>jail.release</c> with the player's Steam ID, which always comes from the calling player
/// agent. On a cluster
/// only the node that simulates the cell knows the prisoner, so every node with the plugin is asked.
/// </summary>
public static class JailOperations
{
    /// <summary>The Octahedron server plugin's ID (<c>Octahedron.xml</c> in CometWorks/worlds).</summary>
    public const string OctahedronPluginId = "F7FB710B-7B41-45D6-B05C-A01DDE0FEE3A";

    public sealed record ReleaseRequest(string? UniqueName = null, string? Prisoner = null);

    public static void AddJailOperations(this IServiceCollection services) =>
        services.AddQuasarOperation<ReleaseRequest, JsonElement>(
            AssistantServiceCollectionExtensions.PluginId,
            "my.jail.release",
            [QuasarPolicyNames.CanActAsPlayer],
            (context, input, token) => ReleaseAsync(context, input, token),
            new()
            {
                Effect = QuasarOperationEffect.Change,
                Area = "my",
                Reversal = QuasarReversal.NotReversible,
                Description =
                    "Lets the player out of the police jail on an Octahedron server when they ask to be let out. "
                    + "With prisoner (a player name) it lets out that player instead, which only works for the "
                    + "prisoner's faction members and the players the prisoner attacked (forgiveness). Answers "
                    + "released and the server's message. Without uniqueName it uses the server the player asked "
                    + "from.",
            }
        );

    private static async Task<JsonElement> ReleaseAsync(
        QuasarOperationContext context,
        ReleaseRequest input,
        CancellationToken token
    )
    {
        var player = Player(context);
        var servers = context.Services.GetRequiredService<IQuasarServerQueries>().GetServers();
        var name = string.IsNullOrWhiteSpace(input.UniqueName)
            ? player.Server
            : input.UniqueName.Trim();
        if (name?.StartsWith("cluster:", StringComparison.OrdinalIgnoreCase) == true)
            name = name["cluster:".Length..];
        var nodes = servers
            .Where(server =>
                name is null
                || string.Equals(server.UniqueName, name, StringComparison.OrdinalIgnoreCase)
            )
            .SelectMany(server => server.Nodes)
            .Where(node => node.HasPlugin(OctahedronPluginId))
            .ToList();
        if (nodes.Count == 0)
            throw new QuasarOperationException(
                409,
                "No online Octahedron server" + (name is null ? "" : $" named '{name}'") + "."
            );
        var companion = context.Services.GetRequiredService<IQuasarCompanionChannel>();
        var prisoner = string.IsNullOrWhiteSpace(input.Prisoner) ? null : input.Prisoner.Trim();
        var request = new { steamId = player.PlayerSteamId, prisoner };
        var answers = await Task.WhenAll(
            nodes.Select(node =>
                companion.SendAsync<object, JsonElement>(
                    node.AgentId,
                    OctahedronPluginId,
                    "jail.release",
                    request,
                    token
                )
            )
        );
        var freed = answers.FirstOrDefault(answer =>
            answer.TryGetProperty("released", out var value)
            && value.ValueKind == JsonValueKind.True
        );
        var released = freed.ValueKind != JsonValueKind.Undefined;
        // A node that knows the prisoner says why it refused; the others only say they have nobody by that name
        var message = released
            ? Message(freed)
            : answers
                .Select(Message)
                .FirstOrDefault(m => m is not null && !m.StartsWith("Nobody called"))
                ?? answers.Select(Message).FirstOrDefault()
                ?? "Not in jail there.";
        return JsonSerializer.SerializeToElement(new { released, message });
    }

    private static string? Message(JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Object
        && answer.TryGetProperty("message", out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
