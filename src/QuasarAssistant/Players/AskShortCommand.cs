using Quasar.Plugin.Abstractions.Commands;

namespace QuasarAssistant.Players;

/// <summary>
/// The player command <c>a</c>, short for <see cref="AskCommand"/>: <c>!a</c> in game and <c>/a</c> on Discord.
/// It runs the same handler, so a player's conversation, question limits and privacy notice are shared with
/// <c>!ask</c>.
/// </summary>
public sealed class AskShortCommand(AskCommand ask) : IQuasarChatCommand
{
    public QuasarChatCommandInfo Info { get; } =
        ask.Info with
        {
            Name = "a",
            Description = "Short for ask: ask the server's assistant.",
        };

    public Task HandleAsync(QuasarChatCommandRequest request, CancellationToken token) =>
        ask.HandleAsync(request, token);
}
