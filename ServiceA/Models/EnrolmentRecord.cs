namespace ServiceA.Models;

public class EnrolmentRecord
{
    public string EnrolmentId { get; set; } = string.Empty;
    public string TeamId { get; set; } = string.Empty;
    public string CourseId { get; set; } = string.Empty;
    public string ResourceId { get; set; } = string.Empty;
    public int Seats { get; set; }
    public string Status { get; set; } = "ACTIVE";
}
