using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Quasar.Plugin.Abstractions.Operations;
using Quasar.Plugin.Abstractions.Security;
using Quasar.Plugin.Abstractions.Servers;
using QuasarAssistant.Jail;

namespace QuasarAssistant.Tests;

/// <summary><c>my.jail.release</c> (SE-2113): the asking player's own Steam ID, and the prisoner they name, to the
/// Octahedron plugin on every node, through core's dispatcher (faked) with fake server queries and a fake companion channel.</summary>
public sealed class JailTests : IAsyncLifetime
{
    private const string Pilot = "76561198000000001";
    private Harness _harness = null!;
    private FakeServers Servers => _harness.Services.GetRequiredService<FakeServers>();
    private FakeCompanion Companion => _harness.Services.GetRequiredService<FakeCompanion>();

    public async Task InitializeAsync() => _harness = await Harness.StartAsync([]);

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private void Octahedron(string name, params string[] nodes) =>
        Servers.Servers.Add(
            new(
                name,
                name,
                nodes.Length > 1,
                nodes
                    .Select(node => new QuasarServerNode(
                        $"{name}-{node}:1",
                        node,
                        [JailOperations.OctahedronPluginId.ToLowerInvariant()]
                    ))
                    .ToList()
            )
        );

    [Fact]
    public async Task OnlyThePlayerAgentMayAskAndOnlyForItself()
    {
        Octahedron("oct", "a");
        var admin = Harness.Person();
        Assert.Equal(403, (await CallAsync(admin)).StatusCode);
        var unlinked = new ClaimsPrincipal(
            PlayerAsk.Identity(QuasarAgentKind.Player, null, null, null, "discord:999", null)
        );
        Assert.Equal(403, (await CallAsync(unlinked)).StatusCode);
        Assert.Empty(Companion.Calls);

        Assert.Equal(
            200,
            (await CallAsync(Player("oct"), new { steamId = "76561198000000999" })).StatusCode
        );
        var call = Assert.Single(Companion.Calls);
        Assert.Equal(
            ("oct-a:1", JailOperations.OctahedronPluginId, "jail.release"),
            (call.AgentId, call.PluginId, call.Operation)
        );
        Assert.Equal(Pilot, call.Request.GetProperty("steamId").GetString());
    }

    [Fact]
    public async Task EveryNodeIsAskedAndOneReleaseIsEnough()
    {
        Octahedron("oct", "a", "b");
        Companion.Answer = (agent, _, _) => new { released = agent == "oct-b:1" };
        var result = Json(await CallAsync(Player("oct")));
        Assert.True(result.GetProperty("released").GetBoolean());
        Assert.Equal(["oct-a:1", "oct-b:1"], Companion.Calls.Select(c => c.AgentId).Order());

        Companion.Answer = (_, _, _) => new { released = false };
        Assert.False(Json(await CallAsync(Player("oct"))).GetProperty("released").GetBoolean());
    }

    [Fact]
    public async Task AFactionMateOrVictimNamesThePrisonerAndHearsWhyNot()
    {
        Octahedron("oct", "a", "b");
        Companion.Answer = (agent, _, _) =>
            agent == "oct-a:1"
                ? new { released = false, message = "Nobody called Rook is in jail." }
                : new
                {
                    released = false,
                    message = "Only Rook's faction, a player they attacked or an admin can free them.",
                };
        var result = Json(await CallAsync(Player("oct"), new { prisoner = " Rook " }));
        Assert.False(result.GetProperty("released").GetBoolean());
        Assert.StartsWith("Only Rook's faction", result.GetProperty("message").GetString());
        Assert.All(
            Companion.Calls,
            call =>
            {
                Assert.Equal("Rook", call.Request.GetProperty("prisoner").GetString());
                Assert.Equal(Pilot, call.Request.GetProperty("steamId").GetString());
            }
        );

        Companion.Answer = (agent, _, _) =>
            agent == "oct-b:1"
                ? new { released = true, message = "Rook is free." }
                : new { released = false, message = "Nobody called Rook is in jail." };
        result = Json(await CallAsync(Player("oct"), new { prisoner = "Rook" }));
        Assert.True(result.GetProperty("released").GetBoolean());
        Assert.Equal("Rook is free.", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task AServerWithoutOctahedronIsRefused()
    {
        Servers.Standalone("plain");
        Assert.Equal(409, (await CallAsync(Player("plain"))).StatusCode);
        Assert.Empty(Companion.Calls);
    }

    [Fact]
    public void TheReleaseIsAPlayerChange()
    {
        var operation = _harness
            .Services.GetServices<QuasarOperation>()
            .Single(op => op.OperationId == "my.jail.release");
        Assert.Equal(new[] { QuasarPolicyNames.CanActAsPlayer }, operation.DefaultPolicies);
        Assert.Equal(QuasarOperationEffect.Change, operation.Metadata.Effect);
        Assert.Equal("my", operation.Metadata.Area);
    }

    private static ClaimsPrincipal Player(string? server) => PlayerAsk.Agent(Pilot, server: server);

    private static JsonElement Json(QuasarOperationResult result)
    {
        Assert.True(result.Error is null, result.Error);
        return JsonSerializer.SerializeToElement(
            result.Value,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        );
    }

    private async Task<QuasarOperationResult> CallAsync(
        ClaimsPrincipal user,
        object? request = null
    )
    {
        await using var scope = _harness.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<IQuasarOperationDispatcher>()
            .DispatchAsync(
                new(user, scope.ServiceProvider),
                AssistantServiceCollectionExtensions.PluginId,
                "my.jail.release",
                JsonSerializer.SerializeToElement(request ?? new { }),
                default
            );
    }
}
