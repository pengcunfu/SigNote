using SuiLanNote.Server.Storage;
using SuiLanNote.Server.Sync;

namespace SuiLanNote.Server;

public sealed class ServerOptions
{
    public string DataDirectory { get; set; } = Path.Combine(Directory.GetCurrentDirectory(), "server-data");
    public string Url { get; set; } = "http://localhost:5180";
    public bool AllowRegistration { get; set; } = true;
    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromDays(30);

    public static ServerOptions FromEnvironment(string[] args)
    {
        var options = new ServerOptions();

        string? data = Environment.GetEnvironmentVariable("SUILANNOTE_SERVER_DATA");
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length)
                data = args[i + 1];
            else if (args[i].StartsWith("--data=", StringComparison.Ordinal))
                data = args[i]["--data=".Length..];
        }
        if (!string.IsNullOrWhiteSpace(data))
            options.DataDirectory = Path.GetFullPath(data.Trim());

        string? url = Environment.GetEnvironmentVariable("SUILANNOTE_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(url))
            options.Url = url.Trim();

        string? allow = Environment.GetEnvironmentVariable("SUILANNOTE_SERVER_ALLOW_REGISTRATION");
        if (!string.IsNullOrWhiteSpace(allow))
            options.AllowRegistration = !(allow.Trim() is "0" or "false" or "False" or "FALSE" or "no");

        string? days = Environment.GetEnvironmentVariable("SUILANNOTE_SERVER_TOKEN_DAYS");
        if (int.TryParse(days, out int parsedDays) && parsedDays > 0)
            options.TokenLifetime = TimeSpan.FromDays(parsedDays);

        return options;
    }
}

public static class ServerApp
{
    private const long MaxRequestBodyBytes = 64 * 1024 * 1024;

    /// <summary>
    /// 构建 Web 应用。测试可传入已创建的 store 与 urlOverride（如 http://127.0.0.1:0 随机端口）。
    /// </summary>
    public static WebApplication Build(string[] args, ServerStore? store = null, string? urlOverride = null, ServerOptions? optionsOverride = null)
    {
        ServerOptions options = optionsOverride ?? ServerOptions.FromEnvironment(args);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = MaxRequestBodyBytes);

        if (!string.IsNullOrWhiteSpace(urlOverride))
            builder.WebHost.UseUrls(urlOverride);
        else if (!string.IsNullOrWhiteSpace(options.Url) && string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
            builder.WebHost.UseUrls(options.Url);

        WebApplication app = builder.Build();

        bool ownsStore = store is null;
        ServerStore db = store ?? new ServerStore(options.DataDirectory);
        if (ownsStore)
            app.Lifetime.ApplicationStopped.Register(() => db.Dispose());

        app.MapGet("/api/health", () => Results.Json(new
        {
            ok = true,
            name = "SuiLanNote Server",
            version = "1.0.0",
            allowRegistration = options.AllowRegistration,
        }));

        app.MapPost("/api/auth/register", (RegisterRequest req) =>
        {
            if (!options.AllowRegistration)
                return ApiError(403, "registration_disabled", "服务器已关闭注册");
            string? usernameError = ServerStore.ValidateUsername(req.Username);
            if (usernameError is not null)
                return ApiError(400, "invalid_username", usernameError);
            string? passwordError = ServerStore.ValidatePassword(req.Password);
            if (passwordError is not null)
                return ApiError(400, "invalid_password", passwordError);

            string username = req.Username.Trim();
            UserRecord? user = db.Register(username, req.Password);
            if (user is null)
                return ApiError(409, "username_taken", "用户名已被占用");
            string token = db.CreateToken(user.Id, options.TokenLifetime);
            return Results.Json(new AuthResponse { Token = token, Username = user.Username });
        });

        app.MapPost("/api/auth/login", (LoginRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
                return ApiError(400, "invalid_input", "请输入用户名和密码");
            UserRecord? user = db.Authenticate(req.Username.Trim(), req.Password);
            if (user is null)
                return ApiError(401, "invalid_credentials", "用户名或密码错误");
            string token = db.CreateToken(user.Id, options.TokenLifetime);
            return Results.Json(new AuthResponse { Token = token, Username = user.Username });
        });

        app.MapPost("/api/auth/logout", (HttpContext ctx) =>
        {
            string? token = ReadBearerToken(ctx);
            if (token is not null)
                db.RevokeToken(token);
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/me", (HttpContext ctx) =>
        {
            IResult? failure = Authorize(ctx, db, out UserRecord user);
            if (failure is not null)
                return failure;
            return Results.Json(new { username = user.Username });
        });

        app.MapGet("/api/spaces", (HttpContext ctx) =>
        {
            IResult? failure = Authorize(ctx, db, out UserRecord user);
            if (failure is not null)
                return failure;
            return Results.Json(new SpacesResponse { Items = db.ListSpaces(user.Id) });
        });

        app.MapPost("/api/spaces", (CreateSpaceRequest req, HttpContext ctx) =>
        {
            IResult? failure = Authorize(ctx, db, out UserRecord user);
            if (failure is not null)
                return failure;
            try
            {
                SpaceInfo space = db.CreateSpace(user.Id, req.Name) ?? throw new InvalidOperationException("创建空间失败");
                return Results.Json(space);
            }
            catch (SyncValidationException ex)
            {
                return ApiError(400, "invalid_name", ex.Message);
            }
        });

        app.MapDelete("/api/spaces/{id}", (string id, HttpContext ctx) =>
        {
            IResult? failure = Authorize(ctx, db, out UserRecord user);
            if (failure is not null)
                return failure;
            if (!db.DeleteSpace(user.Id, id))
                return ApiError(404, "space_not_found", "同步空间不存在");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/spaces/{id}/sync", (string id, SyncRequest req, HttpContext ctx) =>
        {
            IResult? failure = Authorize(ctx, db, out UserRecord user);
            if (failure is not null)
                return failure;
            try
            {
                SyncResponse response = db.ProcessSync(user.Id, id, req);
                return Results.Json(response);
            }
            catch (SpaceNotFoundException)
            {
                return ApiError(404, "space_not_found", "同步空间不存在");
            }
            catch (SyncValidationException ex)
            {
                return ApiError(400, "invalid_sync", ex.Message);
            }
        });

        return app;
    }

    private static string? ReadBearerToken(HttpContext ctx)
    {
        string header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;
        string token = header["Bearer ".Length..].Trim();
        return token.Length == 0 ? null : token;
    }

    private static IResult? Authorize(HttpContext ctx, ServerStore db, out UserRecord user)
    {
        user = null!;
        string? token = ReadBearerToken(ctx);
        if (token is null)
            return ApiError(401, "unauthorized", "缺少访问令牌");
        UserRecord? found = db.AuthenticateToken(token);
        if (found is null)
            return ApiError(401, "invalid_token", "登录已过期，请重新登录");
        user = found;
        return null;
    }

    private static IResult ApiError(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);
}
