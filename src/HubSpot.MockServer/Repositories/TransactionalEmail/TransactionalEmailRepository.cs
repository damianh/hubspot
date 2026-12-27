using System.Text.Json;
using DamianH.HubSpot.KiotaClient.V3.Marketing.TransactionalSingleSend.Models;
using DamianH.HubSpot.KiotaClient.V3.Marketing.Models;
using DamianH.HubSpot.MockServer.Core;

namespace DamianH.HubSpot.MockServer.Repositories.TransactionalEmail;

internal class TransactionalEmailRepository : ISnapshotParticipant
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, EmailSendStatusView> _emailSends = new();
    private readonly Dictionary<string, SmtpApiTokenView> _smtpTokens = new();
    private int _emailSendCounter;
    private int _smtpTokenCounter;

    public int Order => 61;
    public string SnapshotKey => "transactionalEmails";

    public TransactionalEmailRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public EmailSendStatusView SendEmail(PublicSingleSendRequestEgg request)
    {
        lock (_lock)
        {
            var statusId = (++_emailSendCounter).ToString();
            var now = _timeProvider.GetUtcNow();

            var status = new EmailSendStatusView
            {
                StatusId = statusId,
                Status = EmailSendStatusView_status.COMPLETE,
                SendResult = EmailSendStatusView_sendResult.SENT,
                RequestedAt = now,
                StartedAt = now,
                CompletedAt = now,
                EventId = new EventIdView
                {
                    Id = Guid.NewGuid(),
                    Created = now
                }
            };

            _emailSends[statusId] = status;
            return status;
        }
    }

    public EmailSendStatusView? GetEmailSendStatus(string statusId)
    {
        lock (_lock)
        {
            _emailSends.TryGetValue(statusId, out var status);
            return status;
        }
    }

    public SmtpApiTokenView CreateSmtpToken(SmtpApiTokenRequestEgg request)
    {
        lock (_lock)
        {
            var tokenId = (++_smtpTokenCounter).ToString();
            var password = Guid.NewGuid().ToString("N");

            var token = new SmtpApiTokenView
            {
                Id = tokenId,
                CampaignName = request.CampaignName,
                EmailCampaignId = Guid.NewGuid().ToString(),
                CreateContact = request.CreateContact ?? false,
                Password = password,
                CreatedAt = _timeProvider.GetUtcNow(),
                CreatedBy = "mock-server@test.com"
            };

            _smtpTokens[tokenId] = token;
            return token;
        }
    }

    public SmtpApiTokenView? GetSmtpToken(string tokenId)
    {
        lock (_lock)
        {
            if (_smtpTokens.TryGetValue(tokenId, out var token))
            {
                return new SmtpApiTokenView
                {
                    Id = token.Id,
                    CampaignName = token.CampaignName,
                    EmailCampaignId = token.EmailCampaignId,
                    CreateContact = token.CreateContact,
                    CreatedAt = token.CreatedAt,
                    CreatedBy = token.CreatedBy
                };
            }
            return null;
        }
    }

    public CollectionResponseSmtpApiTokenViewForwardPaging ListSmtpTokens(
        string? campaignName = null,
        string? emailCampaignId = null,
        int? limit = null,
        string? after = null)
    {
        lock (_lock)
        {
            var tokens = _smtpTokens.Values.AsEnumerable();

            if (!string.IsNullOrEmpty(campaignName))
            {
                tokens = tokens.Where(t => t.CampaignName == campaignName);
            }

            if (!string.IsNullOrEmpty(emailCampaignId))
            {
                tokens = tokens.Where(t => t.EmailCampaignId == emailCampaignId);
            }

            var tokensList = tokens.OrderBy(t => t.Id).ToList();

            if (!string.IsNullOrEmpty(after))
            {
                var afterIndex = tokensList.FindIndex(t => t.Id == after);
                if (afterIndex >= 0)
                {
                    tokensList = tokensList.Skip(afterIndex + 1).ToList();
                }
            }

            var pageSize = limit ?? 10;
            var results = tokensList.Take(pageSize).Select(t => new SmtpApiTokenView
            {
                Id = t.Id,
                CampaignName = t.CampaignName,
                EmailCampaignId = t.EmailCampaignId,
                CreateContact = t.CreateContact,
                CreatedAt = t.CreatedAt,
                CreatedBy = t.CreatedBy
            }).ToList();

            var response = new CollectionResponseSmtpApiTokenViewForwardPaging
            {
                Results = results
            };

            if (results.Count == pageSize && tokensList.Count > pageSize)
            {
                response.Paging = new ForwardPaging
                {
                    Next = new NextPage
                    {
                        After = results.Last().Id
                    }
                };
            }

            return response;
        }
    }

    public SmtpApiTokenView? ResetSmtpTokenPassword(string tokenId)
    {
        lock (_lock)
        {
            if (_smtpTokens.TryGetValue(tokenId, out var token))
            {
                var newPassword = Guid.NewGuid().ToString("N");
                token.Password = newPassword;

                return new SmtpApiTokenView
                {
                    Id = token.Id,
                    CampaignName = token.CampaignName,
                    EmailCampaignId = token.EmailCampaignId,
                    CreateContact = token.CreateContact,
                    Password = newPassword,
                    CreatedAt = token.CreatedAt,
                    CreatedBy = token.CreatedBy
                };
            }
            return null;
        }
    }

    public bool DeleteSmtpToken(string tokenId)
    {
        lock (_lock)
        {
            return _smtpTokens.Remove(tokenId);
        }
    }

    private static readonly JsonSerializerOptions SnapshotOptions = new(JsonSerializerDefaults.Web);

    public JsonElement ExportSnapshot()
    {
        lock (_lock)
        {
            var dto = new TransactionalEmailSnapshot(
                _emailSendCounter,
                _smtpTokenCounter,
                _emailSends.Values.Select(s => new EmailSendStatusSnapshot(
                    s.StatusId ?? string.Empty,
                    s.Status?.ToString(),
                    s.SendResult?.ToString(),
                    s.RequestedAt,
                    s.StartedAt,
                    s.CompletedAt,
                    s.EventId?.Id,
                    s.EventId?.Created)).ToList(),
                _smtpTokens.Values.Select(t => new SmtpTokenSnapshot(
                    t.Id ?? string.Empty,
                    t.CampaignName,
                    t.EmailCampaignId,
                    t.CreateContact,
                    t.Password,
                    t.CreatedAt,
                    t.CreatedBy)).ToList());
            return JsonSerializer.SerializeToElement(dto, SnapshotOptions);
        }
    }

    public void ImportSnapshot(JsonElement state)
    {
        var dto = state.Deserialize<TransactionalEmailSnapshot>(SnapshotOptions);
        lock (_lock)
        {
            _emailSends.Clear();
            _smtpTokens.Clear();
            _emailSendCounter = 0;
            _smtpTokenCounter = 0;
            if (dto is null) return;

            _emailSendCounter = dto.EmailSendCounter;
            _smtpTokenCounter = dto.SmtpTokenCounter;

            foreach (var s in dto.EmailSends)
            {
                if (string.IsNullOrEmpty(s.StatusId)) continue;
                _emailSends[s.StatusId] = new EmailSendStatusView
                {
                    StatusId = s.StatusId,
                    Status = Enum.TryParse<EmailSendStatusView_status>(s.Status, true, out var st) ? st : EmailSendStatusView_status.COMPLETE,
                    SendResult = Enum.TryParse<EmailSendStatusView_sendResult>(s.SendResult, true, out var sr) ? sr : EmailSendStatusView_sendResult.SENT,
                    RequestedAt = s.RequestedAt,
                    StartedAt = s.StartedAt,
                    CompletedAt = s.CompletedAt,
                    EventId = s.EventId.HasValue ? new EventIdView { Id = s.EventId.Value, Created = s.EventCreated } : null
                };
            }

            foreach (var t in dto.SmtpTokens)
            {
                if (string.IsNullOrEmpty(t.Id)) continue;
                _smtpTokens[t.Id] = new SmtpApiTokenView
                {
                    Id = t.Id,
                    CampaignName = t.CampaignName,
                    EmailCampaignId = t.EmailCampaignId,
                    CreateContact = t.CreateContact,
                    Password = t.Password,
                    CreatedAt = t.CreatedAt,
                    CreatedBy = t.CreatedBy
                };
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _emailSends.Clear();
            _smtpTokens.Clear();
            _emailSendCounter = 0;
            _smtpTokenCounter = 0;
        }
    }

    private sealed record EmailSendStatusSnapshot(
        string StatusId,
        string? Status,
        string? SendResult,
        DateTimeOffset? RequestedAt,
        DateTimeOffset? StartedAt,
        DateTimeOffset? CompletedAt,
        Guid? EventId,
        DateTimeOffset? EventCreated);

    private sealed record SmtpTokenSnapshot(
        string Id,
        string? CampaignName,
        string? EmailCampaignId,
        bool? CreateContact,
        string? Password,
        DateTimeOffset? CreatedAt,
        string? CreatedBy);

    private sealed record TransactionalEmailSnapshot(
        int EmailSendCounter,
        int SmtpTokenCounter,
        List<EmailSendStatusSnapshot> EmailSends,
        List<SmtpTokenSnapshot> SmtpTokens);
}
