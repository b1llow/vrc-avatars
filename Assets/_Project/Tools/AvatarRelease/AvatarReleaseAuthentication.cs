using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using VRC.Core;

internal interface IAvatarReleaseCredentials
{
    Task<string> ReadUsernameAsync();
    Task<string> ReadPasswordAsync();
    Task<string> ReadTotpAsync();
}

internal enum AvatarReleaseLoginResult
{
    SignedIn, TotpRequired, UnsupportedChallenge
}

internal static class AvatarReleaseAuthentication
{
    internal static Task EnsureAsync() => EnsureAsync(SessionIsValidAsync, Credentials, LoginAsync, VerifyTotpAsync);

    private static IAvatarReleaseCredentials Credentials()
    {
        var provider = AvatarReleaseOnePassword.FromConfiguration();
        if (provider != null) RequireProduction();
        return provider;
    }

    internal static async Task EnsureAsync(Func<Task<bool>> sessionIsValid, Func<IAvatarReleaseCredentials> credentials,
        Func<string, string, Task<AvatarReleaseLoginResult>> login, Func<string, string, string, Task> verifyTotp)
    {
        if (await sessionIsValid()) return;
        var source = credentials();
        if (source == null)
            throw new InvalidOperationException("The VRChat SDK is signed out. Sign into the SDK or configure its 1Password login item.");
        string username = await source.ReadUsernameAsync();
        string password = await source.ReadPasswordAsync();
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new InvalidOperationException("The VRChat login item is missing a username or password.");
        var result = await login(username, password);
        if (result == AvatarReleaseLoginResult.SignedIn) return;
        if (result != AvatarReleaseLoginResult.TotpRequired)
            throw new InvalidOperationException("The account requested an unsupported MFA challenge. Use an authenticator TOTP or sign in through the SDK.");
        string code = await source.ReadTotpAsync();
        if (code == null || code.Length != 6 || code.Any(digit => digit < '0' || digit > '9'))
            throw new InvalidOperationException("The VRChat login item did not return a six-digit TOTP.");
        await verifyTotp(username, password, code);
        // The SDK Account tab finishes a successful TOTP verification with the original login request.
        if (await login(username, password) != AvatarReleaseLoginResult.SignedIn)
            throw new InvalidOperationException("The VRChat SDK did not establish a session after TOTP verification.");
    }

    internal static bool IsAuthenticatedResponse(bool validUser, int status)
    {
        if (validUser && status >= 200 && status < 300) return true;
        if (!validUser && status == 401) return false;
        throw StatusError("verify the current SDK session", status);
    }

    private static InvalidOperationException StatusError(string operation, int status)
    {
        string result = status > 0 ? "HTTP " + status : "no confirmed HTTP status";
        return new InvalidOperationException("VRChat could not " + operation + " (" + result + ").");
    }

    private static void RequireProduction()
    {
        if (VRCSdkControlPanel.ApiEnvironment != ApiServerEnvironment.Release ||
            API.GetApiUrl() != "https://api.vrchat.cloud/api/1/")
            throw new InvalidOperationException("The 1Password login item can only be used with the production VRChat API.");
    }

    private static async Task<T> WithTimeout<T>(Task<T> task, string operation)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(60))) != task)
            throw new TimeoutException("The VRChat SDK timed out while " + operation + ".");
        return await task;
    }

    private static async Task<bool> SessionIsValidAsync()
    {
        // Use the environment selected by the SDK for a cold start. Preserve any explicitly configured custom URL.
        if (API.GetApiUrl() == "https://api.vrchat.cloud/api/1/" && VRCSdkControlPanel.ApiEnvironment != ApiServerEnvironment.Release)
            API.SetApiUrlFromEnvironment(VRCSdkControlPanel.ApiEnvironment);
        API.SetOnlineMode(true);
        if (!ConfigManager.RemoteConfig.IsInitialized())
        {
            var ready = new TaskCompletionSource<bool>();
            ConfigManager.RemoteConfig.Init(() => ready.TrySetResult(true));
            await WithTimeout(ready.Task, "loading remote configuration");
        }
        if (!ApiCredentials.IsLoaded())
        {
            // Load() converts credential-store exceptions to an error log and false. A store failure is inconclusive.
            bool storeError = false;
            void OnLog(string message, string stack, LogType kind)
            {
                if (kind == LogType.Error || kind == LogType.Exception) storeError = true;
            }
            bool loaded;
            Application.logMessageReceived += OnLog;
            try { loaded = ApiCredentials.Load(); }
            finally { Application.logMessageReceived -= OnLog; }
            if (storeError || (!loaded && APIUser.IsLoggedIn))
                throw new InvalidOperationException("The SDK credential store could not confirm its session.");
            if (!loaded) return false;
        }
        var probe = new TaskCompletionSource<(bool valid, int status)>();
        APIUser.InitialFetchCurrentUser(
            response => probe.TrySetResult((response?.Model is APIUser user && APIUser.CurrentUser?.id == user.id &&
                !string.IsNullOrEmpty(user.id), 200)),
            error => probe.TrySetResult((false, error?.Code ?? 0)));
        var result = await WithTimeout(probe.Task, "checking the cached SDK session");
        return IsAuthenticatedResponse(result.valid, result.status);
    }

    // The SDK's optional API debug category logs request bodies, including the TOTP verification payload.
    private static async Task<T> SensitiveRequest<T>(Func<Task<T>> send)
    {
        RequireProduction();
        bool trace = VRC.Core.Logger.CategoryIsEnabled("API");
        if (trace) VRC.Core.Logger.DisableCategory("API");
        try
        {
            if (VRC.Core.Logger.CategoryIsEnabled("API"))
                throw new InvalidOperationException("Disable forced SDK request tracing before using the 1Password login item.");
            return await send();
        }
        finally { if (trace) VRC.Core.Logger.EnableCategory("API"); }
    }

    private static Task<AvatarReleaseLoginResult> LoginAsync(string username, string password) =>
        SensitiveRequest(async () =>
        {
            var login = new TaskCompletionSource<(ApiModelContainer<APIUser> user, ApiModelContainer<API2FA> challenge)>();
            APIUser.Login(username, password,
                user => login.TrySetResult((user, null)),
                error => login.TrySetException(StatusError("sign in", error?.Code ?? 0)),
                challenge => login.TrySetResult((null, challenge)));
            var response = await WithTimeout(login.Task, "signing in");
            if (response.challenge != null)
            {
                var methods = (response.challenge.Model as API2FA)?.requiresTwoFactorAuth;
                if (methods == null || !methods.Contains(API2FA.TIME_BASED_ONE_TIME_PASSWORD_AUTHENTICATION))
                    return AvatarReleaseLoginResult.UnsupportedChallenge;
                if (response.challenge.Cookies == null || !response.challenge.Cookies.TryGetValue("auth", out var partial) ||
                    string.IsNullOrEmpty(partial))
                    throw new InvalidOperationException("The SDK did not return the session cookie for its TOTP challenge.");
                ApiCredentials.Set(username, username, "vrchat", partial);
                return AvatarReleaseLoginResult.TotpRequired;
            }
            var user = response.user?.Model as APIUser;
            if (user == null || string.IsNullOrEmpty(user.id) || APIUser.CurrentUser?.id != user.id)
                throw new InvalidOperationException("The SDK did not confirm the signed-in account.");
            var cookies = response.user.Cookies;
            if (cookies != null && cookies.TryGetValue("auth", out var token) && !string.IsNullOrEmpty(token))
            {
                cookies.TryGetValue("twoFactorAuth", out var secondFactor);
                ApiCredentials.Set(user.username, username, "vrchat", token, secondFactor);
            }
            else ApiCredentials.SetHumanName(user.username);
            // Upload requests use the SDK's stored cookies. A successful Basic-auth response alone does not prove
            // those cookies belong to the same account, particularly when no replacement cookie was sent.
            if (!await SessionIsValidAsync() || APIUser.CurrentUser?.id != user.id)
                throw new InvalidOperationException("The SDK did not confirm a reusable session for the signed-in account.");
            return AvatarReleaseLoginResult.SignedIn;
        });

    private static Task VerifyTotpAsync(string username, string password, string code) =>
        SensitiveRequest(async () =>
        {
            var result = new TaskCompletionSource<bool>();
            APIUser.VerifyTwoFactorAuthCode(code, API2FA.TIME_BASED_ONE_TIME_PASSWORD_AUTHENTICATION, username, password,
                success => result.TrySetResult(true),
                error => result.TrySetException(StatusError("verify the authenticator code", error?.Code ?? 0)));
            return await WithTimeout(result.Task, "verifying the authenticator code");
        });
}
