using System.Collections.Concurrent;
using ServiceA.Models;
using ServiceB.Grpc;

namespace ServiceA.Services;

public record ServiceResult<T>(bool Ok, int StatusCode, string Code, string Message, T? Data);

public class EnrolmentService
{
    private static readonly object _lock = new();
    private static readonly ConcurrentDictionary<string, EnrolmentRecord> _enrolments = new();
    private readonly SeatCapacity.SeatCapacityClient _capacityClient;

    public EnrolmentService(SeatCapacity.SeatCapacityClient capacityClient)
    {
        _capacityClient = capacityClient;
    }

    public async Task<ServiceResult<EnrolmentRecord>> CreateAsync(string teamId, string courseId, string resourceId, int seats)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(courseId) || string.IsNullOrWhiteSpace(resourceId))
            return Fail<EnrolmentRecord>(400, "INVALID_INPUT", "teamId, courseId, and resourceId are required.");

        if (seats < 1 || seats > 5)
            return Fail<EnrolmentRecord>(400, "INVALID_SEATS", "Seats must be between 1 and 5 per enrolment.");

        lock (_lock)
        {
            bool duplicateActive = _enrolments.Values.Any(e =>
                e.Status == "ACTIVE" &&
                string.Equals(e.TeamId, teamId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.CourseId, courseId, StringComparison.OrdinalIgnoreCase));

            if (duplicateActive)
                return Fail<EnrolmentRecord>(409, "DUPLICATE_ACTIVE_ENROLMENT", "Team already has an active enrolment for this course.");
        }

        string enrolmentId = $"ENR-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

        var reserveReply = await _capacityClient.ReserveSeatsAsync(new SeatChangeRequest
        {
            OperationId = enrolmentId,
            ResourceId = resourceId,
            Seats = seats
        });

        if (!reserveReply.Success)
        {
            int status = reserveReply.ErrorCode == "NOT_FOUND" ? 404 : 409;
            return Fail<EnrolmentRecord>(status, reserveReply.ErrorCode, reserveReply.Message);
        }

        var record = new EnrolmentRecord
        {
            EnrolmentId = enrolmentId,
            TeamId = teamId,
            CourseId = courseId,
            ResourceId = resourceId,
            Seats = seats,
            Status = "ACTIVE"
        };

        lock (_lock)
        {
            _enrolments[enrolmentId] = record;
        }

        return new ServiceResult<EnrolmentRecord>(true, 201, "CREATED", "Enrolment created.", record);
    }

    public ServiceResult<EnrolmentRecord> GetById(string enrolmentId)
    {
        if (!_enrolments.TryGetValue(enrolmentId, out var record))
            return Fail<EnrolmentRecord>(404, "NOT_FOUND", $"Enrolment '{enrolmentId}' was not found.");

        return new ServiceResult<EnrolmentRecord>(true, 200, "OK", "Found.", record);
    }

    public IReadOnlyCollection<EnrolmentRecord> GetAll() => _enrolments.Values.ToList();

    public async Task<ServiceResult<EnrolmentRecord>> UpdateSeatsAsync(string enrolmentId, int newSeats)
    {
        if (newSeats < 1 || newSeats > 5)
            return Fail<EnrolmentRecord>(400, "INVALID_SEATS", "Seats must be between 1 and 5 per enrolment.");

        if (!_enrolments.TryGetValue(enrolmentId, out var current))
            return Fail<EnrolmentRecord>(404, "NOT_FOUND", $"Enrolment '{enrolmentId}' was not found.");

        if (current.Status != "ACTIVE")
            return Fail<EnrolmentRecord>(409, "INACTIVE_ENROLMENT", "Only active enrolments can be updated.");

        if (current.Seats == newSeats)
            return new ServiceResult<EnrolmentRecord>(true, 200, "OK", "Seat count unchanged.", current);

        var adjustReply = await _capacityClient.AdjustSeatsAsync(new SeatAdjustRequest
        {
            OperationId = $"{enrolmentId}-UPD-{Guid.NewGuid().ToString("N")[..6]}",
            ResourceId = current.ResourceId,
            NewSeats = newSeats,
            PreviousSeats = current.Seats
        });

        if (!adjustReply.Success)
        {
            int status = adjustReply.ErrorCode == "NOT_FOUND" ? 404 : 409;
            return Fail<EnrolmentRecord>(status, adjustReply.ErrorCode, adjustReply.Message);
        }

        lock (_lock)
        {
            current.Seats = newSeats;
        }

        return new ServiceResult<EnrolmentRecord>(true, 200, "UPDATED", "Enrolment seats updated.", current);
    }

    public async Task<ServiceResult<EnrolmentRecord>> CancelAsync(string enrolmentId)
    {
        if (!_enrolments.TryGetValue(enrolmentId, out var current))
            return Fail<EnrolmentRecord>(404, "NOT_FOUND", $"Enrolment '{enrolmentId}' was not found.");

        if (current.Status == "CANCELLED")
            return new ServiceResult<EnrolmentRecord>(true, 200, "ALREADY_CANCELLED", "Enrolment is already cancelled.", current);

        var releaseReply = await _capacityClient.ReleaseSeatsAsync(new SeatReleaseRequest
        {
            OperationId = $"{enrolmentId}-CANCEL",
            ResourceId = current.ResourceId,
            Seats = current.Seats
        });

        if (!releaseReply.Success && releaseReply.ErrorCode != "DUPLICATE_RELEASE")
            return Fail<EnrolmentRecord>(409, releaseReply.ErrorCode, releaseReply.Message);

        lock (_lock)
        {
            current.Status = "CANCELLED";
        }

        return new ServiceResult<EnrolmentRecord>(true, 200, "CANCELLED", "Enrolment cancelled and seats released.", current);
    }

    public async Task<CapacityReply> GetResourceAvailabilityAsync(string resourceId)
    {
        return await _capacityClient.GetAvailabilityAsync(new ResourceRequest { ResourceId = resourceId });
    }

    public async Task ResetAllAsync()
    {
        await _capacityClient.ResetCapacityAsync(new ResetRequest());
        lock (_lock)
        {
            _enrolments.Clear();
        }
    }

    private static ServiceResult<T> Fail<T>(int statusCode, string code, string message) =>
        new(false, statusCode, code, message, default);
}
