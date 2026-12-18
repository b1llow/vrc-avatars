using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

public static class AvatarReleaseLoginChecks
{
    private sealed class Scenario : IAvatarReleaseCredentials
    {
        internal readonly List<string> Calls = new List<string>();
        internal Func<Task<bool>> CheckSession = () => Task.FromResult(false);
        internal Func<Task> Verify = () => Task.CompletedTask;
        internal readonly Queue<AvatarReleaseLoginResult> Replies = new Queue<AvatarReleaseLoginResult>();
        internal bool MissingSource, DenyPassword, DenyTotp;

        internal Task Run()
        {
            return AvatarReleaseAuthentication.EnsureAsync(
                () => { Calls.Add("session"); return CheckSession(); },
                () => { Calls.Add("source"); return MissingSource ? null : this; },
                (user, password) =>
                {
                    Require(user == "fixture-user" && password == "fixture-password", "wrong sign-in inputs");
                    Calls.Add("login");
                    if (Replies.Count == 0) throw new InvalidOperationException("simulated SDK denial");
                    return Task.FromResult(Replies.Dequeue());
                },
                (user, password, code) =>
                {
                    Require(user == "fixture-user" && password == "fixture-password" && code == "123456", "wrong MFA inputs");
                    Calls.Add("verify");
                    return Verify();
                });
        }

        public Task<string> ReadUsernameAsync()
        {
            Calls.Add("user");
            return Task.FromResult("fixture-user");
        }
        public Task<string> ReadPasswordAsync()
        {
            Calls.Add("password");
            if (DenyPassword) throw new InvalidOperationException("simulated vault denial");
            return Task.FromResult("fixture-password");
        }
        public Task<string> ReadTotpAsync()
        {
            Calls.Add("totp");
            if (DenyTotp) throw new TimeoutException("simulated vault timeout");
            return Task.FromResult("123456");
        }
        internal void Expect(params string[] expected)
        {
            Require(Calls.SequenceEqual(expected), "unexpected calls: " + string.Join(", ", Calls));
        }
    }

    [MenuItem("Tools/Avatar Release/Run Login Regression Checks")]
    public static void Run()
    {
        RunChecks().GetAwaiter().GetResult();
        Debug.Log("AVATAR_RELEASE_LOGIN_CHECKS_PASS");
    }

    internal static async Task RunChecks()
    {
        var valid = new Scenario { CheckSession = () => Task.FromResult(AvatarReleaseAuthentication.IsAuthenticatedResponse(true, 200)) };
        await valid.Run();
        valid.Expect("session");

        foreach (int status in new[] { 0, 200, 403, 429, 500 })
        {
            var failedProbe = new Scenario { CheckSession = () => Task.FromResult(AvatarReleaseAuthentication.IsAuthenticatedResponse(false, status)) };
            await Reject(failedProbe);
            failedProbe.Expect("session");
        }
        var timedOut = new Scenario { CheckSession = () => throw new TimeoutException("simulated SDK timeout") };
        await Reject(timedOut);
        timedOut.Expect("session");

        var expired = new Scenario { CheckSession = () => Task.FromResult(AvatarReleaseAuthentication.IsAuthenticatedResponse(false, 401)) };
        expired.Replies.Enqueue(AvatarReleaseLoginResult.SignedIn);
        await expired.Run();
        expired.Expect("session", "source", "user", "password", "login");

        var missing = new Scenario { MissingSource = true };
        await Reject(missing);
        missing.Expect("session", "source");
        var noPassword = new Scenario { DenyPassword = true };
        await Reject(noPassword);
        noPassword.Expect("session", "source", "user", "password");
        var rejected = new Scenario();
        await Reject(rejected);
        rejected.Expect("session", "source", "user", "password", "login");
        var email = new Scenario();
        email.Replies.Enqueue(AvatarReleaseLoginResult.UnsupportedChallenge);
        await Reject(email);
        email.Expect("session", "source", "user", "password", "login");

        var success = new Scenario();
        success.Replies.Enqueue(AvatarReleaseLoginResult.TotpRequired);
        success.Replies.Enqueue(AvatarReleaseLoginResult.SignedIn);
        await success.Run();
        success.Expect("session", "source", "user", "password", "login", "totp", "verify", "login");
        var noCode = new Scenario { DenyTotp = true };
        noCode.Replies.Enqueue(AvatarReleaseLoginResult.TotpRequired);
        await Reject(noCode);
        noCode.Expect("session", "source", "user", "password", "login", "totp");
        var badCode = new Scenario { Verify = () => throw new InvalidOperationException("simulated invalid OTP") };
        badCode.Replies.Enqueue(AvatarReleaseLoginResult.TotpRequired);
        await Reject(badCode);
        badCode.Expect("session", "source", "user", "password", "login", "totp", "verify");
        var repeated = new Scenario();
        repeated.Replies.Enqueue(AvatarReleaseLoginResult.TotpRequired);
        repeated.Replies.Enqueue(AvatarReleaseLoginResult.TotpRequired);
        await Reject(repeated);
        repeated.Expect("session", "source", "user", "password", "login", "totp", "verify", "login");
    }

    private static async Task Reject(Scenario scenario)
    {
        try { await scenario.Run(); }
        catch (Exception) { return; }
        throw new InvalidOperationException("Expected the simulated login to fail.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
