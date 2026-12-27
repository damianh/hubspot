namespace DamianH.HubSpot.MockServer.Repositories.Conversation;

internal class ConversationRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, ConversationData> _conversations = new();
    private readonly Dictionary<string, List<MessageData>> _conversationMessages = new();
    private long _nextConversationId = 1;
    private long _nextMessageId = 1;

    public ConversationRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public ConversationData CreateConversation(string? channelId = null, string? inboxId = null, string? status = null)
    {
        lock (_lock)
        {
            var id = (++_nextConversationId).ToString();
            var now = _timeProvider.GetUtcNow();

            var conversation = new ConversationData
            {
                Id = id,
                CreatedAt = now,
                UpdatedAt = now,
                Status = status ?? "OPEN",
                ChannelId = channelId ?? "default-channel",
                InboxId = inboxId ?? "default-inbox",
                Participants = [],
                LatestMessageTimestamp = now
            };

            _conversations[id] = conversation;
            _conversationMessages[id] = [];

            return conversation;
        }
    }

    public ConversationData? GetConversation(string conversationId)
    {
        lock (_lock)
        {
            return _conversations.GetValueOrDefault(conversationId);
        }
    }

    public List<ConversationData> ListConversations(string? status = null, int? limit = null, string? after = null)
    {
        lock (_lock)
        {
            var conversations = _conversations.Values.AsEnumerable();

            if (!string.IsNullOrEmpty(status))
            {
                conversations = conversations.Where(c => c.Status == status);
            }

            if (!string.IsNullOrEmpty(after))
            {
                conversations = conversations.Where(c => string.Compare(c.Id, after, StringComparison.Ordinal) > 0);
            }

            conversations = conversations.OrderBy(c => c.CreatedAt);

            if (limit.HasValue)
            {
                conversations = conversations.Take(limit.Value);
            }

            return conversations.ToList();
        }
    }

    public ConversationData? UpdateConversationStatus(string conversationId, string status)
    {
        lock (_lock)
        {
            if (!_conversations.TryGetValue(conversationId, out var conversation))
            {
                return null;
            }

            conversation.Status = status;
            conversation.UpdatedAt = _timeProvider.GetUtcNow();

            return conversation;
        }
    }

    public ConversationData? AssignConversation(string conversationId, string ownerId)
    {
        lock (_lock)
        {
            if (!_conversations.TryGetValue(conversationId, out var conversation))
            {
                return null;
            }

            conversation.AssignedTo = ownerId;
            conversation.UpdatedAt = _timeProvider.GetUtcNow();

            return conversation;
        }
    }

    public MessageData AddMessage(string conversationId, string text, string senderType, string senderId, string? messageType = null)
    {
        lock (_lock)
        {
            if (!_conversations.TryGetValue(conversationId, out var conversation))
            {
                throw new InvalidOperationException($"Conversation {conversationId} not found");
            }

            var messageId = (++_nextMessageId).ToString();
            var now = _timeProvider.GetUtcNow();

            var message = new MessageData
            {
                Id = messageId,
                ConversationId = conversationId,
                Type = messageType ?? "MESSAGE",
                Text = text,
                CreatedAt = now,
                SenderActorId = senderId,
                SenderType = senderType
            };

            if (!_conversationMessages.TryGetValue(conversationId, out var messages))
            {
                messages = [];
                _conversationMessages[conversationId] = messages;
            }

            messages.Add(message);

            // Update conversation
            conversation.LatestMessageTimestamp = now;
            conversation.UpdatedAt = now;

            if (!conversation.Participants.Contains(senderId))
            {
                conversation.Participants.Add(senderId);
            }

            return message;
        }
    }

    public List<MessageData> ListMessages(string conversationId, int? limit = null)
    {
        lock (_lock)
        {
            if (!_conversationMessages.TryGetValue(conversationId, out var messages))
            {
                return [];
            }

            var result = messages.OrderBy(m => m.CreatedAt).AsEnumerable();

            if (limit.HasValue)
            {
                result = result.Take(limit.Value);
            }

            return result.ToList();
        }
    }

    public void DeleteConversation(string conversationId)
    {
        lock (_lock)
        {
            _conversations.Remove(conversationId);
            _conversationMessages.Remove(conversationId);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _conversations.Clear();
            _conversationMessages.Clear();
            _nextConversationId = 1;
            _nextMessageId = 1;
        }
    }
}
