using System.Text;
using SigNote.Server.Admin;
using SigNote.Server.Storage;
using SigNote.Server.Sync;

namespace SigNote.Server;

public sealed class ServerOptions
{
    public string DataDirectory { get; set; } = Path.Combine(Directory.GetCurrentDirectory(), "server-data");
    public string Url { get; set; } = "http://localhost:5180";
    public bool AllowRegistration { get; set; } = true;
    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromDays(30);
    public string? AdminUsername { get; set; }
    public string? AdminPassword { get; set; }

    public static ServerOptions FromEnvironment(string[] args)
    {
        DotEnv.Load();
        var options = new ServerOptions();

        string? data = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_DATA");
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--data" && i + 1 < args.Length)
                data = args[i + 1];
            else if (args[i].StartsWith("--data=", StringComparison.Ordinal))
                data = args[i]["--data=".Length..];
        }
        if (!string.IsNullOrWhiteSpace(data))
            options.DataDirectory = Path.GetFullPath(data.Trim());

        string? url = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_URL");
        if (!string.IsNullOrWhiteSpace(url))
            options.Url = url.Trim();

        string? allow = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_ALLOW_REGISTRATION");
        if (!string.IsNullOrWhiteSpace(allow))
            options.AllowRegistration = !(allow.Trim() is "0" or "false" or "False" or "FALSE" or "no");

        string? days = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_TOKEN_DAYS");
        if (int.TryParse(days, out int parsedDays) && parsedDays > 0)
            options.TokenLifetime = TimeSpan.FromDays(parsedDays);

        options.AdminUsername = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_ADMIN_USER");
        options.AdminPassword = Environment.GetEnvironmentVariable("SIGNOTE_SERVER_ADMIN_PASSWORD");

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

        if (!string.IsNullOrWhiteSpace(options.AdminUsername) && !string.IsNullOrEmpty(options.AdminPassword))
        {
            if (db.EnsureBootstrapAdmin(options.AdminUsername, options.AdminPassword) is null)
                Console.Error.WriteLine("[warn] SIGNOTE_SERVER_ADMIN_USER / SIGNOTE_SERVER_ADMIN_PASSWORD 不合法，管理员账号未创建");
        }
        else if (db.CountAdmins() == 0)
        {
            Console.Error.WriteLine("[warn] 尚未配置管理员账号：请在 .env 中设置 SIGNOTE_SERVER_ADMIN_USER 与 SIGNOTE_SERVER_ADMIN_PASSWORD 后重启");
        }

        bool RegistrationAllowed() => options.AllowRegistration && db.GetBoolSetting("allowRegistration", true);

        // 相对跳转：部署在反向代理子路径（如 /signote/）下时仍指向 {prefix}/admin
        app.MapGet("/", () => Results.Redirect("admin"));
        app.MapGet("/admin", () => Results.Text(AdminPage.Html, "text/html", Encoding.UTF8));

        app.MapGet("/api/health", () => Results.Json(new
        {
            ok = true,
            name = "SigNote Server",
            version = ServerVersion,
            allowRegistration = RegistrationAllowed(),
        }));

        // ------------------------------------------------------------------ 账号

        app.MapPost("/api/auth/register", (RegisterRequest req) =>
        {
            if (!RegistrationAllowed())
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
            return Results.Json(new AuthResponse { Token = token, Username = user.Username, IsAdmin = user.IsAdmin });
        });

        app.MapPost("/api/auth/login", (LoginRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
                return ApiError(400, "invalid_input", "请输入用户名和密码");
            AuthOutcome outcome = db.Authenticate(req.Username.Trim(), req.Password);
            if (outcome.Disabled)
                return ApiError(403, "account_disabled", "账号已被管理员禁用");
            UserRecord? user = outcome.User;
            if (user is null)
                return ApiError(401, "invalid_credentials", "用户名或密码错误");
            string token = db.CreateToken(user.Id, options.TokenLifetime);
            return Results.Json(new AuthResponse { Token = token, Username = user.Username, IsAdmin = user.IsAdmin });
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
            return Results.Json(new { id = user.Id, username = user.Username, isAdmin = user.IsAdmin });
        });

        // ------------------------------------------------------------------ 同步空间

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

        // ------------------------------------------------------------------ 管理后台

        // 管理后台只允许管理员登录；普通账号不能通过此入口获取令牌
        app.MapPost("/api/admin/login", (LoginRequest req) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrEmpty(req.Password))
                return ApiError(400, "invalid_input", "请输入用户名和密码");
            AuthOutcome outcome = db.Authenticate(req.Username.Trim(), req.Password);
            if (outcome.Disabled)
                return ApiError(403, "account_disabled", "账号已被管理员禁用");
            UserRecord? user = outcome.User;
            if (user is null)
                return ApiError(401, "invalid_credentials", "用户名或密码错误");
            if (!user.IsAdmin)
                return ApiError(403, "forbidden", "该账号不是管理员，无法登录管理后台");
            string token = db.CreateToken(user.Id, options.TokenLifetime);
            return Results.Json(new AuthResponse { Token = token, Username = user.Username, IsAdmin = user.IsAdmin });
        });

        app.MapGet("/api/admin/overview", (HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            AdminOverview overview = db.GetOverview();
            overview.AllowRegistration = RegistrationAllowed();
            overview.RegistrationLocked = !options.AllowRegistration;
            overview.Version = ServerVersion;
            return Results.Json(overview);
        });

        app.MapGet("/api/admin/users", (string? query, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            return Results.Json(new AdminListResponse<AdminUserInfo> { Items = db.ListUsers(query) });
        });

        app.MapPost("/api/admin/users", (AdminCreateUserRequest req, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            string? usernameError = ServerStore.ValidateUsername(req.Username);
            if (usernameError is not null)
                return ApiError(400, "invalid_username", usernameError);
            string? passwordError = ServerStore.ValidatePassword(req.Password);
            if (passwordError is not null)
                return ApiError(400, "invalid_password", passwordError);
            string username = req.Username.Trim();
            UserRecord? user = db.CreateUser(username, req.Password, req.IsAdmin);
            if (user is null)
                return ApiError(409, "username_taken", "用户名已被占用");
            return Results.Json(db.GetUserInfo(user.Id) ?? new AdminUserInfo
            {
                Id = user.Id,
                Username = user.Username,
                IsAdmin = user.IsAdmin,
                CreatedAt = user.CreatedAt,
            });
        });

        app.MapPatch("/api/admin/users/{id}", (string id, AdminUpdateUserRequest req, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out UserRecord admin);
            if (failure is not null)
                return failure;
            UserRecord? target = db.FindUserById(id);
            if (target is null)
                return ApiError(404, "user_not_found", "用户不存在");
            if (req.Password is not null)
            {
                string? passwordError = ServerStore.ValidatePassword(req.Password);
                if (passwordError is not null)
                    return ApiError(400, "invalid_password", passwordError);
            }
            if (target.Id == admin.Id && req.Disabled == true)
                return ApiError(400, "cannot_modify_self", "不能禁用当前登录的管理员账号");
            if (target.IsAdmin && !target.Disabled && (req.Disabled == true || req.IsAdmin == false) && db.CountAdmins() <= 1)
                return ApiError(400, "last_admin", "至少需要保留一个可用的管理员账号");

            UserRecord? updated = db.UpdateUser(id, req.Disabled, req.IsAdmin, req.Password);
            if (updated is null)
                return ApiError(404, "user_not_found", "用户不存在");
            return Results.Json(db.GetUserInfo(id) ?? new AdminUserInfo());
        });

        app.MapDelete("/api/admin/users/{id}", (string id, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out UserRecord admin);
            if (failure is not null)
                return failure;
            UserRecord? target = db.FindUserById(id);
            if (target is null)
                return ApiError(404, "user_not_found", "用户不存在");
            if (target.Id == admin.Id)
                return ApiError(400, "cannot_modify_self", "不能删除当前登录的管理员账号");
            if (target.IsAdmin && !target.Disabled && db.CountAdmins() <= 1)
                return ApiError(400, "last_admin", "至少需要保留一个可用的管理员账号");
            if (!db.DeleteUser(id))
                return ApiError(404, "user_not_found", "用户不存在");
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/admin/users/{id}/spaces", (string id, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            List<AdminSpaceInfo>? spaces = db.ListUserSpaces(id);
            if (spaces is null)
                return ApiError(404, "user_not_found", "用户不存在");
            return Results.Json(new AdminListResponse<AdminSpaceInfo> { Items = spaces });
        });

        app.MapGet("/api/admin/spaces/{id}/files", (string id, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            List<AdminFileInfo>? files = db.ListSpaceFiles(id);
            if (files is null)
                return ApiError(404, "space_not_found", "同步空间不存在");
            return Results.Json(new AdminListResponse<AdminFileInfo> { Items = files });
        });

        app.MapDelete("/api/admin/spaces/{id}", (string id, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            if (!db.DeleteSpaceAsAdmin(id))
                return ApiError(404, "space_not_found", "同步空间不存在");
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/admin/settings", (HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            return Results.Json(new AdminSettings
            {
                AllowRegistration = RegistrationAllowed(),
                RegistrationLocked = !options.AllowRegistration,
            });
        });

        app.MapPut("/api/admin/settings", (AdminUpdateSettingsRequest req, HttpContext ctx) =>
        {
            IResult? failure = AuthorizeAdmin(ctx, db, out _);
            if (failure is not null)
                return failure;
            if (req.AllowRegistration is bool allow)
            {
                if (!options.AllowRegistration && allow)
                    return ApiError(403, "registration_locked", "服务器启动参数已关闭注册，无法在后台开启");
                db.SetSetting("allowRegistration", allow ? "1" : "0");
            }
            return Results.Json(new AdminSettings
            {
                AllowRegistration = RegistrationAllowed(),
                RegistrationLocked = !options.AllowRegistration,
            });
        });

        return app;
    }

    private static string ServerVersion =>
        typeof(ServerApp).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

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

    private static IResult? AuthorizeAdmin(HttpContext ctx, ServerStore db, out UserRecord user)
    {
        IResult? failure = Authorize(ctx, db, out user);
        if (failure is not null)
            return failure;
        if (!user.IsAdmin)
            return ApiError(403, "forbidden", "需要管理员权限");
        return null;
    }

    private static IResult ApiError(int status, string code, string message) =>
        Results.Json(new { error = new { code, message } }, statusCode: status);
}
