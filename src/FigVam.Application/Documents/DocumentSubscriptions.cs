using System.Runtime.CompilerServices;
using System.Diagnostics.Metrics;
using System.Text.Json.Serialization;

namespace FigVam.Application.Documents;

public sealed record DocumentSubscriptionMessage(string Code, long Revision, CommittedDocumentEvent? Change = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PresenceParticipant>? Participants = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SelfActorId = null);

public interface IDocumentSubscriptions
{
    IAsyncEnumerable<DocumentSubscriptionMessage> ReadAsync(Guid documentId, long lastSeenRevision,
        DocumentActor actor, CancellationToken cancellationToken = default, bool includePresence = false);
}

// The journal cursor is also the subscription cursor: no process-local publish/subscribe boundary exists.
public sealed class DocumentSubscriptions(IDocumentReconnectReader reader, IDocumentAuthorization authorization, IDocumentPresence? presence = null)
    : IDocumentSubscriptions
{
    private static readonly Meter Meter = new("FigVam.DocumentSubscriptions");
    private static readonly Histogram<long> Lag = Meter.CreateHistogram<long>("figvam.document.subscription.lag", "revisions");
    public async IAsyncEnumerable<DocumentSubscriptionMessage> ReadAsync(Guid documentId, long lastSeenRevision,
        DocumentActor actor,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, bool includePresence = false)
    {
        var result = await reader.ReadAsync(documentId, lastSeenRevision, actor, cancellationToken);
        var heartbeat = Environment.TickCount64;
        long? presenceVersion = null;
        yield return new("READY", lastSeenRevision);
        while (true)
        {
            if (result.Revision is { } current) Lag.Record(current - lastSeenRevision);
            if (result.Code == "FORBIDDEN")
            {
                yield return new("FORBIDDEN", lastSeenRevision);
                yield break;
            }
            if (result.Code != "EVENTS")
            {
                yield return new("RECONNECT_REQUIRED", lastSeenRevision);
                yield break;
            }
            foreach (var change in result.Events!)
            {
                // A batch may wait on a slow transport. Recheck membership immediately before each delivery.
                if (!await authorization.CanReadAsync(actor, documentId, cancellationToken))
                {
                    yield return new("FORBIDDEN", lastSeenRevision);
                    yield break;
                }
                if (change.Revision != lastSeenRevision + 1)
                {
                    yield return new("RECONNECT_REQUIRED", lastSeenRevision);
                    yield break;
                }
                yield return new("CHANGE", change.Revision, change);
                lastSeenRevision = change.Revision;
            }
            if (includePresence && presence is not null &&
                await presence.ReadIfChangedAsync(documentId, actor, presenceVersion, cancellationToken) is { } snapshot)
            {
                if (snapshot.Result.Code == "FORBIDDEN")
                {
                    yield return new("FORBIDDEN", lastSeenRevision);
                    yield break;
                }
                presenceVersion = snapshot.Version;
                yield return new("PRESENCE", lastSeenRevision, Participants: snapshot.Result.Participants,
                    SelfActorId: actor.Id);
            }
            if (Environment.TickCount64 - heartbeat >= 10_000)
            {
                yield return new("HEARTBEAT", lastSeenRevision);
                heartbeat = Environment.TickCount64;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            result = await reader.ReadAsync(documentId, lastSeenRevision, actor, cancellationToken);
        }
    }
}
