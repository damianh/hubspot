using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer;

public class ThreadSafetyStressTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task PortalConcurrencyGate_enforces_reader_writer_exclusion_writer_preference_and_reentrancy()
    {
        var gate = new PortalConcurrencyGate();

        // Spawn two independent readers that hold the gate concurrently
        var reader1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReaders = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var reader1 = Task.Run(async () =>
        {
            using (await gate.EnterReadAsync(_ct))
            {
                // Same-flow re-entrant read succeeds without deadlocking
                using (gate.EnterRead())
                {
                }

                // Upgrading read -> write on the same async flow is rejected
                Should.Throw<InvalidOperationException>(() => gate.EnterWrite());

                reader1Entered.SetResult();
                await releaseReaders.Task;
            }
        }, _ct);

        var reader2 = Task.Run(async () =>
        {
            using (await gate.EnterReadAsync(_ct))
            {
                reader2Entered.SetResult();
                await releaseReaders.Task;
            }
        }, _ct);

        await Task.WhenAll(reader1Entered.Task, reader2Entered.Task);

        // A writer on an independent flow must wait while readers are active
        var writerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerTask = Task.Run(async () =>
        {
            using (await gate.EnterWriteAsync(_ct))
            {
                // Re-entrant read and write inside active write succeed without deadlocking
                using (gate.EnterRead())
                using (gate.EnterWrite())
                {
                }

                writerEntered.SetResult();
                await releaseWriter.Task;
            }
        }, _ct);

        // Give writer time to enqueue, then launch a new reader that must queue behind the waiting writer
        await Task.Delay(30, _ct);
        writerEntered.Task.IsCompleted.ShouldBeFalse();

        var queuedReaderEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queuedReaderTask = Task.Run(async () =>
        {
            using (await gate.EnterReadAsync(_ct))
            {
                queuedReaderEntered.SetResult();
            }
        }, _ct);

        await Task.Delay(30, _ct);
        writerEntered.Task.IsCompleted.ShouldBeFalse();
        queuedReaderEntered.Task.IsCompleted.ShouldBeFalse();

        // Release both initial readers -> writer acquires exclusively while queued reader stays blocked
        releaseReaders.SetResult();
        await Task.WhenAll(reader1, reader2);
        await writerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), _ct);
        queuedReaderEntered.Task.IsCompleted.ShouldBeFalse();

        // Release writer -> queued reader enters and completes
        releaseWriter.SetResult();
        await writerTask;
        await queuedReaderTask;
        queuedReaderEntered.Task.IsCompleted.ShouldBeTrue();

        // Cancellation while waiting for write leaves the gate healthy
        var holdEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = Task.Run(async () =>
        {
            using (await gate.EnterReadAsync(_ct))
            {
                holdEntered.SetResult();
                await releaseHold.Task;
            }
        }, _ct);
        await holdEntered.Task;

        using (var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30)))
        {
            await Should.ThrowAsync<OperationCanceledException>(async () =>
            {
                using (await gate.EnterWriteAsync(cancelCts.Token))
                {
                }
            });
        }

        releaseHold.SetResult();
        await holder;

        // Subsequent write succeeds cleanly after canceled waiter
        using (await gate.EnterWriteAsync(_ct))
        {
        }
    }

    [Fact]
    public async Task Concurrent_CRM_requests_and_snapshot_operations_remain_consistent()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        const int writerCount = 8;
        const int recordsPerWriter = 10;

        var crmTasks = Enumerable.Range(0, writerCount).Select(w => Task.Run(async () =>
        {
            for (var i = 0; i < recordsPerWriter; i++)
            {
                var email = $"worker{w}.item{i}@example.com";
                var createResp = await http.PostAsJsonAsync("/crm/v3/objects/contacts", new
                {
                    properties = new { email, firstname = $"W{w}-{i}" }
                }, _ct);
                createResp.StatusCode.ShouldBe(HttpStatusCode.Created);
                var id = (await createResp.Content.ReadFromJsonAsync<JsonElement>(_ct)).GetProperty("id").GetString()!;

                var patchResp = await http.PatchAsJsonAsync($"/crm/v3/objects/contacts/{id}", new
                {
                    properties = new { lastname = $"Updated-{i}" }
                }, _ct);
                patchResp.StatusCode.ShouldBe(HttpStatusCode.OK);

                var getResp = await http.GetAsync($"/crm/v3/objects/contacts/{id}", _ct);
                getResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }, _ct)).ToList();

        var snapshotTask = Task.Run(async () =>
        {
            for (var i = 0; i < 10; i++)
            {
                var snapResp = await http.GetAsync("/_sim/snapshot", _ct);
                snapResp.StatusCode.ShouldBe(HttpStatusCode.OK);
                var json = await snapResp.Content.ReadAsStringAsync(_ct);
                json.ShouldContain("crmRecords");
                await Task.Delay(5, _ct);
            }
        }, _ct);

        await Task.WhenAll(crmTasks.Append(snapshotTask));

        server.Records.GetAll("0-1").Count.ShouldBe(writerCount * recordsPerWriter);
    }

    [Fact]
    public async Task Concurrent_upserts_and_creates_on_same_unique_email_produce_single_record()
    {
        await using var server = await HubSpotMockServer.StartNew();

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var upsertTasks = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            await startGate.Task;
            return server.Commands.UpsertRecord(
                "contacts",
                "upsert-race@example.com",
                "email",
                new Dictionary<string, string?> { ["firstname"] = $"Upsert-{i}" });
        }, _ct)).ToArray();

        var createTasks = Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            await startGate.Task;
            return server.Commands.CreateRecord(
                "contacts",
                new Dictionary<string, string?>
                {
                    ["email"] = "upsert-race@example.com",
                    ["firstname"] = $"Create-{i}"
                });
        }, _ct)).ToArray();

        startGate.SetResult();
        var upsertResults = await Task.WhenAll(upsertTasks);
        var createResults = await Task.WhenAll(createTasks);

        upsertResults.All(r => r.IsSuccess).ShouldBeTrue();
        createResults.Count(r => r.IsSuccess).ShouldBeLessThanOrEqualTo(1);
        createResults.Where(r => !r.IsSuccess).All(r => r.ValidationError?.StatusCode == 409).ShouldBeTrue();

        var allContacts = server.Records.GetAll("0-1");
        allContacts.Count.ShouldBe(1);
        allContacts[0].GetEffectivePropertyValue("email").ShouldBe("upsert-race@example.com");
    }

    [Fact]
    public async Task Concurrent_requests_across_non_CRM_repositories_succeed_without_errors()
    {
        await using var server = await HubSpotMockServer.StartNew();
        using var http = new HttpClient { BaseAddress = server.Uri };

        var tasks = new List<Task>();

        // Concurrent webhook subscriptions
        for (var i = 0; i < 8; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                var resp = await http.PostAsJsonAsync("/webhooks/v3/100/subscriptions", new
                {
                    eventType = "contact.propertyChange",
                    propertyName = $"prop_{idx}",
                    active = true
                }, _ct);
                resp.IsSuccessStatusCode.ShouldBeTrue();
                var listResp = await http.GetAsync("/webhooks/v3/100/subscriptions", _ct);
                listResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            }, _ct));
        }

        // Concurrent lists
        for (var i = 0; i < 8; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                var resp = await http.PostAsJsonAsync("/crm/v3/lists", new
                {
                    name = $"Concurrent List {idx}",
                    objectTypeId = "0-1",
                    processingType = "MANUAL"
                }, _ct);
                resp.IsSuccessStatusCode.ShouldBeTrue();
            }, _ct));
        }

        // Concurrent blog posts
        for (var i = 0; i < 8; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                var resp = await http.PostAsJsonAsync("/cms/v3/blogs/posts", new
                {
                    name = $"Concurrent Post {idx}",
                    slug = $"concurrent-post-{idx}"
                }, _ct);
                resp.IsSuccessStatusCode.ShouldBeTrue();
                var listResp = await http.GetAsync("/cms/v3/blogs/posts", _ct);
                listResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            }, _ct));
        }

        // Concurrent HubDB tables
        for (var i = 0; i < 6; i++)
        {
            var idx = i;
            tasks.Add(Task.Run(async () =>
            {
                var resp = await http.PostAsJsonAsync("/cms/v3/hubdb/tables", new
                {
                    name = $"table_{idx}",
                    label = $"Table {idx}"
                }, _ct);
                resp.IsSuccessStatusCode.ShouldBeTrue();
                var listResp = await http.GetAsync("/cms/v3/hubdb/tables", _ct);
                listResp.StatusCode.ShouldBe(HttpStatusCode.OK);
            }, _ct));
        }

        await Task.WhenAll(tasks);
    }
}
