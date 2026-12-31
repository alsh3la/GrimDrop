using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Windows.Security.Credentials;
using Windows.Security.Cryptography.Core;
using Windows.Storage.Streams;

namespace Drop;

/// Windows Hello for the vault. Windows keeps a key that only a face, finger or the Windows PIN can use, and signs the same random bytes with it each time.
/// That signature is always the same and nobody else can make it, so it is what locks the vault's key.
public static class VaultHello
{
    public static async Task<bool> SupportedAsync()
    {
        try { return await KeyCredentialManager.IsSupportedAsync(); }
        catch (Exception ex) { Log.Quiet(ex); return false; }
    }

    /// Makes the key and signs with it: Windows asks twice. Null when the user said no.
    public static async Task<(byte[] Secret, byte[] Challenge)?> SetUpAsync(string name)
    {
        using var front = new KeepInFront();
        var made = await KeyCredentialManager.RequestCreateAsync(name, KeyCredentialCreationOption.ReplaceExisting);
        if (made.Status != KeyCredentialStatus.Success) return Refused(made.Status);
        var challenge = RandomNumberGenerator.GetBytes(64);
        if (await SignAsync(made.Credential, challenge) is not { } signature) return null;
        // Only this kind of signature is the same every time. With another one the vault would never open.
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(made.Credential.RetrievePublicKey(CryptographicPublicKeyBlobType.X509SubjectPublicKeyInfo).ToArray(), out _);
        if (!rsa.VerifyData(challenge, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) throw new NotSupportedException("Windows Hello on this PC can't be used for the vault. Your PIN works as before.");
        return (SHA256.HashData(signature), challenge);
    }

    /// What opens the vault, or null when the user said no or Windows doesn't have the key any more.
    public static async Task<byte[]?> AskAsync(string name, byte[] challenge)
    {
        using var front = new KeepInFront();
        var found = await KeyCredentialManager.OpenAsync(name);
        if (found.Status == KeyCredentialStatus.NotFound) return [];
        return found.Status == KeyCredentialStatus.Success && await SignAsync(found.Credential, challenge) is { } signature ? SHA256.HashData(signature) : null;
    }

    public static async Task RemoveAsync(string name)
    {
        try { await KeyCredentialManager.DeleteAsync(name); } catch (Exception ex) { Log.Quiet(ex); }
    }

    private static (byte[], byte[])? Refused(KeyCredentialStatus status) =>
        status is KeyCredentialStatus.UserCanceled or KeyCredentialStatus.UserPrefersPassword ? null : throw new NotSupportedException("Windows Hello didn't answer. Set it up in Windows' Settings › Accounts › Sign-in options first.");

    private static async Task<byte[]?> SignAsync(KeyCredential credential, byte[] challenge)
    {
        var signed = await credential.RequestSignAsync(challenge.AsBuffer());
        return signed.Status == KeyCredentialStatus.Success ? signed.Result.ToArray() : null;
    }

    /// Windows opens its question behind other windows when a program like Grim asks. This brings it to the front.
    private sealed class KeepInFront : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public KeepInFront() => _ = Task.Run(async () =>
        {
            try
            {
                for (var i = 0; i < 40; i++)
                {
                    await Task.Delay(150, _stop.Token);
                    var question = FindWindow("Credential Dialog Xaml Host", null);
                    if (question != IntPtr.Zero && GetForegroundWindow() != question) SetForegroundWindow(question);
                }
            }
            catch (OperationCanceledException) { }
        });

        public void Dispose() => _stop.Cancel();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string type, string? title);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
