using Quasar.Plugin.Abstractions.Commands;
using Quasar.Plugin.Abstractions.Security;
using QuasarAssistant.Agent;
using QuasarAssistant.Settings;
using QuasarAssistant.Storage;

namespace QuasarAssistant.Players;

/// <summary>
/// The player command <c>report</c>: <c>!report</c> in game and <c>/report</c> on Discord. It files the player's
/// bug report as a hand-over for the admins, with who, where and when, and tells the player it was filed. No model
/// runs, so it works when the backends are down and costs no question.
/// </summary>
public sealed class ReportCommand(
    SettingsStore settings,
    ConversationStore conversations,
    HandoverService handovers,
    HandoverStore store
) : IQuasarChatCommand
{
    public QuasarChatCommandInfo Info { get; } =
        new(
            "report",
            "Report a bug to the server's admins.",
            "description",
            "What went wrong, and where",
            QuasarChatCommandScope.Player,
            "Filing your report..."
        );

    /// <summary>How a report's hand-over reason starts, so the admins tell it from an assistant's hand-over.</summary>
    public const string ReasonPrefix = "Bug report: ";

    /// <summary>A player's unhandled reports at most, so one player can't flood the admin channel.</summary>
    public const int MaxOpen = 3;

    public const string TooMany =
        "You already have 3 reports waiting for the admins. Wait until they look at them.";

    public async Task HandleAsync(QuasarChatCommandRequest request, CancellationToken token)
    {
        if (!settings.Current.Player.Enabled)
        {
            await request.ReplyAsync(AskCommand.NotEnabled, token);
            return;
        }
        QuasarAgentIdentity? agent = null;
        request.Caller?.IsQuasarAgent(out agent);
        var name = agent?.PlayerName ?? "Discord user " + request.Source.DiscordUserId;
        // The player's !ask conversation, so the admins see what they asked before.
        var conversation = conversations.Keyed(
            ConversationStore.PlayerPrefix + request.ConversationKey,
            name,
            AssistantRoles.Player,
            request.ConversationKey
        );
        var key = ConversationStore.PlayerKey(conversation.OwnerSubject);
        if (
            store.Open.Count(item =>
                item.PlayerKey == key
                && item.Reason.StartsWith(ReasonPrefix, StringComparison.Ordinal)
            ) >= MaxOpen
        )
        {
            await request.ReplyAsync(TooMany, token);
            return;
        }
        var handover = await handovers.CreateAsync(
            conversation,
            AskCommand.Source(request.Source),
            ReasonPrefix + request.Text,
            token
        );
        await request.ReplyAsync(
            $"Thanks, your report {handover.Id} was filed. The admins will look at it.",
            token
        );
    }
}
