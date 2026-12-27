namespace DamianH.HubSpot.MockServer.Repositories.Sequence;

internal class SequenceRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Sequence> _sequences = new();
    private readonly Dictionary<string, SequenceEnrollment> _enrollments = new();
    private readonly Dictionary<string, List<string>> _enrollmentsByContact = new();
    private readonly Dictionary<string, List<string>> _enrollmentsBySequence = new();
    private int _nextEnrollmentId = 1;

    public SequenceRepository(TimeProvider timeProvider) => _timeProvider = timeProvider;

    public Sequence? GetSequence(string sequenceId)
    {
        lock (_lock)
        {
            _sequences.TryGetValue(sequenceId, out var sequence);
            return sequence;
        }
    }

    public IReadOnlyList<Sequence> GetAllSequences()
    {
        lock (_lock)
        {
            return _sequences.Values.ToList();
        }
    }

    public void AddSequence(Sequence sequence)
    {
        lock (_lock)
        {
            _sequences[sequence.Id] = sequence;
        }
    }

    public SequenceEnrollment CreateEnrollment(string contactId, string sequenceId, int userId)
    {
        lock (_lock)
        {
            var enrollmentId = (_nextEnrollmentId++).ToString();
            var enrollment = new SequenceEnrollment
            {
                EnrollmentId = enrollmentId,
                ContactId = contactId,
                SequenceId = sequenceId,
                UserId = userId,
                State = "ENROLLED",
                EnrolledAt = _timeProvider.GetUtcNow()
            };

            _enrollments[enrollmentId] = enrollment;

            if (!_enrollmentsByContact.TryGetValue(contactId, out var contactList))
            {
                contactList = [];
                _enrollmentsByContact[contactId] = contactList;
            }
            contactList.Add(enrollmentId);

            if (!_enrollmentsBySequence.TryGetValue(sequenceId, out var sequenceList))
            {
                sequenceList = [];
                _enrollmentsBySequence[sequenceId] = sequenceList;
            }
            sequenceList.Add(enrollmentId);

            return enrollment;
        }
    }

    public SequenceEnrollment? GetEnrollment(string enrollmentId)
    {
        lock (_lock)
        {
            _enrollments.TryGetValue(enrollmentId, out var enrollment);
            return enrollment;
        }
    }

    public IReadOnlyList<SequenceEnrollment> GetEnrollmentsByContact(string contactId)
    {
        lock (_lock)
        {
            if (!_enrollmentsByContact.TryGetValue(contactId, out var enrollmentIds))
            {
                return [];
            }

            return enrollmentIds
                .Select(id => _enrollments.GetValueOrDefault(id))
                .Where(e => e != null)
                .ToList()!;
        }
    }

    public IReadOnlyList<SequenceEnrollment> GetEnrollmentsBySequence(string sequenceId)
    {
        lock (_lock)
        {
            if (!_enrollmentsBySequence.TryGetValue(sequenceId, out var enrollmentIds))
            {
                return [];
            }

            return enrollmentIds
                .Select(id => _enrollments.GetValueOrDefault(id))
                .Where(e => e != null)
                .ToList()!;
        }
    }

    public void UpdateEnrollmentState(string enrollmentId, string newState)
    {
        lock (_lock)
        {
            if (_enrollments.TryGetValue(enrollmentId, out var enrollment))
            {
                _enrollments[enrollmentId] = enrollment with { State = newState };
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _sequences.Clear();
            _enrollments.Clear();
            _enrollmentsByContact.Clear();
            _enrollmentsBySequence.Clear();
            _nextEnrollmentId = 1;
        }
    }
}
