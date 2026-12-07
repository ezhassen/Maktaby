using Maktaby.Core.Interfaces;
using Maktaby.Core.Models;

namespace Maktaby.Core.Services;

/// <summary>
/// Bounded tool-calling loop. The model sees the system prompt plus the ongoing conversation; every
/// tool call is executed by <see cref="IWidgetAgentTools"/> and its result appended as a tool
/// message, so compile/preview errors become feedback the model can fix.
/// </summary>
public sealed class WidgetAgent : IWidgetAgent
{
    private readonly IAiChatProvider _provider;

    public WidgetAgent(IAiChatProvider provider) => _provider = provider;

    public Task<WidgetAgentResult> RunAsync(
        WidgetAgentContext context,
        string userPrompt,
        CancellationToken cancellationToken = default)
        => RunAsync(context, AiChatMessage.User(userPrompt), cancellationToken);

    public async Task<WidgetAgentResult> RunAsync(
        WidgetAgentContext context,
        AiChatMessage userMessage,
        CancellationToken cancellationToken = default)
    {
        context.Messages.Add(userMessage);

        var conversation = new List<AiChatMessage> { AiChatMessage.System(context.SystemPrompt) };
        conversation.AddRange(context.Messages);

        int maxSteps = Math.Max(1, context.MaxSteps);
        for (int step = 0; step < maxSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var reply = await _provider.CompleteAsync(
                context.Provider, conversation, context.Tools.Definitions, cancellationToken, context.OnTextDelta).ConfigureAwait(true);

            context.Messages.Add(reply);
            conversation.Add(reply);

            if (reply.ToolCalls is not { Count: > 0 })
            {
                return new WidgetAgentResult { Text = reply.Content };
            }

            foreach (var call in reply.ToolCalls)
            {
                string output;
                try
                {
                    output = await context.Tools.ExecuteAsync(call.Name, call.ArgumentsJson, cancellationToken).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A failing tool is a result the model can react to, not a dead run.
                    output = "Tool failed: " + ex.Message;
                }

                var toolMessage = AiChatMessage.ToolResult(call, output);
                context.Messages.Add(toolMessage);
                conversation.Add(toolMessage);
            }
        }

        return new WidgetAgentResult { HitStepLimit = true, Text = "Stopped after the step limit." };
    }
}
