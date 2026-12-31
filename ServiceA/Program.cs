using System.IdentityModel.Tokens.Jwt;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using ServiceA.Services;
using ServiceB.Grpc;

var builder = WebApplication.CreateBuilder(args);

string capacityUrl = Environment.GetEnvironmentVariable("CAPACITY_GRPC_URL") ?? "http://localhost:5005";
string jwtKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY") ?? "DevOnlySecretKeyForSCM4010Assignment2124009!";
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));

builder.Services.AddGrpcClient<SeatCapacity.SeatCapacityClient>(options =>
{
    options.Address = new Uri(capacityUrl);
});

builder.Services.AddSingleton<EnrolmentService>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

app.UseWebSockets();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "ServiceA", capacityUrl }));

app.MapPost("/auth/token", (TokenRequest? req) =>
{
    var claims = new[]
    {
        new Claim(ClaimTypes.Name, string.IsNullOrWhiteSpace(req?.Username) ? "student-2124009" : req.Username),
        new Claim("assignment", "4010")
    };

    var token = new JwtSecurityToken(
        claims: claims,
        expires: DateTime.UtcNow.AddHours(8),
        signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)
    );

    return Results.Ok(new { token = new JwtSecurityTokenHandler().WriteToken(token) });
});

app.MapPost("/soap", async (HttpContext ctx, EnrolmentService service) =>
{
    using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
    string xml = await reader.ReadToEndAsync();
    string responseXml = await Soap11Handler.HandleAsync(xml, service);
    bool isFault = responseXml.Contains("<soap:Fault>", StringComparison.Ordinal);
    ctx.Response.StatusCode = isFault ? 500 : 200;
    ctx.Response.ContentType = "text/xml; charset=utf-8";
    await ctx.Response.WriteAsync(responseXml);
});

app.Map("/ws", async (HttpContext ctx, EnrolmentService service) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("Expected a WebSocket connection.");
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    var buffer = new byte[4096];

    while (socket.State == WebSocketState.Open)
    {
        var sb = new StringBuilder();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ctx.RequestAborted);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", ctx.RequestAborted);
                return;
            }
            sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        } while (!result.EndOfMessage);

        object replyObj = await HandleWsMessageAsync(sb.ToString(), service);
        string replyJson = JsonSerializer.Serialize(replyObj);
        byte[] outBytes = Encoding.UTF8.GetBytes(replyJson);
        await socket.SendAsync(new ArraySegment<byte>(outBytes), WebSocketMessageType.Text, true, ctx.RequestAborted);
    }
});

var api = app.MapGroup("/api").RequireAuthorization();

api.MapGet("/resources/{resourceId}/availability", async (string resourceId, EnrolmentService service) =>
{
    var reply = await service.GetResourceAvailabilityAsync(resourceId);
    if (!reply.Found)
        return Results.NotFound(new { error = "NOT_FOUND", message = reply.Message });

    return Results.Ok(new
    {
        resourceId = reply.ResourceId,
        availableSeats = reply.AvailableSeats,
        totalSeats = reply.TotalSeats
    });
});

api.MapGet("/enrolments", (EnrolmentService service) => Results.Ok(service.GetAll()));

api.MapGet("/enrolments/{id}", (string id, EnrolmentService service) =>
{
    var res = service.GetById(id);
    return res.Ok ? Results.Ok(res.Data) : Results.Json(new { error = res.Code, message = res.Message }, statusCode: res.StatusCode);
});

api.MapPost("/enrolments", async (CreateEnrolmentRequest req, EnrolmentService service) =>
{
    var res = await service.CreateAsync(req.TeamId, req.CourseId, req.ResourceId, req.Seats);
    return res.Ok
        ? Results.Created($"/api/enrolments/{res.Data!.EnrolmentId}", res.Data)
        : Results.Json(new { error = res.Code, message = res.Message }, statusCode: res.StatusCode);
});

api.MapPut("/enrolments/{id}", async (string id, UpdateEnrolmentRequest req, EnrolmentService service) =>
{
    var res = await service.UpdateSeatsAsync(id, req.Seats);
    return res.Ok ? Results.Ok(res.Data) : Results.Json(new { error = res.Code, message = res.Message }, statusCode: res.StatusCode);
});

api.MapDelete("/enrolments/{id}", async (string id, EnrolmentService service) =>
{
    var res = await service.CancelAsync(id);
    return res.Ok ? Results.Ok(res.Data) : Results.Json(new { error = res.Code, message = res.Message }, statusCode: res.StatusCode);
});

app.Run("http://0.0.0.0:5000");

static async Task<object> HandleWsMessageAsync(string rawJson, EnrolmentService service)
{
    try
    {
        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;
        string action = root.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";

        string Str(string prop) => root.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        int Int(string prop) => root.TryGetProperty(prop, out var p) && p.TryGetInt32(out int v) ? v : 0;

        switch (action.ToLowerInvariant())
        {
            case "availability":
            {
                var r = await service.GetResourceAvailabilityAsync(Str("resourceId"));
                return new { ok = r.Found, action, data = r };
            }
            case "create":
            {
                var r = await service.CreateAsync(Str("teamId"), Str("courseId"), Str("resourceId"), Int("seats"));
                return new { ok = r.Ok, statusCode = r.StatusCode, code = r.Code, message = r.Message, data = r.Data };
            }
            case "update":
            {
                var r = await service.UpdateSeatsAsync(Str("enrolmentId"), Int("seats"));
                return new { ok = r.Ok, statusCode = r.StatusCode, code = r.Code, message = r.Message, data = r.Data };
            }
            case "cancel":
            {
                var r = await service.CancelAsync(Str("enrolmentId"));
                return new { ok = r.Ok, statusCode = r.StatusCode, code = r.Code, message = r.Message, data = r.Data };
            }
            case "get":
            {
                var r = service.GetById(Str("enrolmentId"));
                return new { ok = r.Ok, statusCode = r.StatusCode, code = r.Code, message = r.Message, data = r.Data };
            }
            case "list":
            {
                return new { ok = true, data = service.GetAll() };
            }
            default:
                return new { ok = false, error = "UNKNOWN_ACTION", message = $"Unsupported action '{action}'." };
        }
    }
    catch (Exception ex)
    {
        return new { ok = false, error = "BAD_JSON", message = ex.Message };
    }
}

record TokenRequest(string? Username);
record CreateEnrolmentRequest(string TeamId, string CourseId, string ResourceId, int Seats);
record UpdateEnrolmentRequest(int Seats);
