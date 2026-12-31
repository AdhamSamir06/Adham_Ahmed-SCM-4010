using System.Globalization;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace ServiceA.Services;

public static class Soap11Handler
{
    public static async Task<string> HandleAsync(string requestXml, EnrolmentService service)
    {
        try
        {
            var doc = XDocument.Parse(requestXml);
            XNamespace soapEnv = "http://schemas.xmlsoap.org/soap/envelope/";
            var body = doc.Root?.Element(soapEnv + "Body") ?? doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
            var operation = body?.Elements().FirstOrDefault();

            if (operation is null)
                return Fault("Client", "Missing SOAP Body operation element.");

            string opName = operation.Name.LocalName;
            string Val(string name) => operation.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? string.Empty;

            switch (opName)
            {
                case "GetAvailability":
                {
                    string resourceId = Val("resourceId");
                    var reply = await service.GetResourceAvailabilityAsync(resourceId);
                    if (!reply.Found)
                        return Fault("Client", reply.Message);

                    return Envelope($"""
                        <GetAvailabilityResponse xmlns="http://scm4010.local/soap/enrolment">
                          <found>true</found>
                          <resourceId>{Esc(reply.ResourceId)}</resourceId>
                          <availableSeats>{reply.AvailableSeats}</availableSeats>
                          <totalSeats>{reply.TotalSeats}</totalSeats>
                        </GetAvailabilityResponse>
                        """);
                }

                case "CreateEnrolment":
                {
                    string teamId = Val("teamId");
                    string courseId = Val("courseId");
                    string resourceId = Val("resourceId");
                    if (!int.TryParse(Val("seats"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seats))
                        return Fault("Client", "seats must be an integer.");

                    var res = await service.CreateAsync(teamId, courseId, resourceId, seats);
                    if (!res.Ok || res.Data is null)
                        return Fault("Client", $"{res.Code}: {res.Message}");

                    var d = res.Data;
                    return Envelope($"""
                        <CreateEnrolmentResponse xmlns="http://scm4010.local/soap/enrolment">
                          <enrolmentId>{Esc(d.EnrolmentId)}</enrolmentId>
                          <teamId>{Esc(d.TeamId)}</teamId>
                          <courseId>{Esc(d.CourseId)}</courseId>
                          <resourceId>{Esc(d.ResourceId)}</resourceId>
                          <seats>{d.Seats}</seats>
                          <status>{Esc(d.Status)}</status>
                        </CreateEnrolmentResponse>
                        """);
                }

                case "UpdateEnrolment":
                {
                    string enrolmentId = Val("enrolmentId");
                    if (!int.TryParse(Val("seats"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seats))
                        return Fault("Client", "seats must be an integer.");

                    var res = await service.UpdateSeatsAsync(enrolmentId, seats);
                    if (!res.Ok || res.Data is null)
                        return Fault("Client", $"{res.Code}: {res.Message}");

                    var d = res.Data;
                    return Envelope($"""
                        <UpdateEnrolmentResponse xmlns="http://scm4010.local/soap/enrolment">
                          <enrolmentId>{Esc(d.EnrolmentId)}</enrolmentId>
                          <seats>{d.Seats}</seats>
                          <status>{Esc(d.Status)}</status>
                        </UpdateEnrolmentResponse>
                        """);
                }

                case "CancelEnrolment":
                {
                    string enrolmentId = Val("enrolmentId");
                    var res = await service.CancelAsync(enrolmentId);
                    if (!res.Ok || res.Data is null)
                        return Fault("Client", $"{res.Code}: {res.Message}");

                    var d = res.Data;
                    return Envelope($"""
                        <CancelEnrolmentResponse xmlns="http://scm4010.local/soap/enrolment">
                          <enrolmentId>{Esc(d.EnrolmentId)}</enrolmentId>
                          <status>{Esc(d.Status)}</status>
                        </CancelEnrolmentResponse>
                        """);
                }

                case "GetEnrolment":
                {
                    string enrolmentId = Val("enrolmentId");
                    var res = service.GetById(enrolmentId);
                    if (!res.Ok || res.Data is null)
                        return Fault("Client", $"{res.Code}: {res.Message}");

                    var d = res.Data;
                    return Envelope($"""
                        <GetEnrolmentResponse xmlns="http://scm4010.local/soap/enrolment">
                          <enrolmentId>{Esc(d.EnrolmentId)}</enrolmentId>
                          <teamId>{Esc(d.TeamId)}</teamId>
                          <courseId>{Esc(d.CourseId)}</courseId>
                          <resourceId>{Esc(d.ResourceId)}</resourceId>
                          <seats>{d.Seats}</seats>
                          <status>{Esc(d.Status)}</status>
                        </GetEnrolmentResponse>
                        """);
                }

                default:
                    return Fault("Client", $"Unsupported SOAP operation '{opName}'.");
            }
        }
        catch (Exception ex)
        {
            return Fault("Server", ex.Message);
        }
    }

    private static string Envelope(string innerBodyXml) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body>
            {innerBodyXml}
          </soap:Body>
        </soap:Envelope>
        """;

    private static string Fault(string faultCode, string faultString) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body>
            <soap:Fault>
              <faultcode>{Esc(faultCode)}</faultcode>
              <faultstring>{Esc(faultString)}</faultstring>
            </soap:Fault>
          </soap:Body>
        </soap:Envelope>
        """;

    private static string Esc(string? value) => SecurityElement.Escape(value ?? string.Empty) ?? string.Empty;
}
