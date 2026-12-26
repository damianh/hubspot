using System.Text.Json;

namespace DamianH.HubSpot.MockServer.Core;

public interface ISnapshotParticipant
{
    string SnapshotKey { get; }

    JsonElement ExportSnapshot();

    void ImportSnapshot(JsonElement state);

    void Reset();
}
