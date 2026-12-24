using Windows.Security.Credentials;
using Windows.Security.Credentials.UI;

namespace Doorking.WinUI.Services;

public abstract record WindowsHelloResult
{
    private WindowsHelloResult() { }

    public sealed record Success : WindowsHelloResult;
    public sealed record Cancelled : WindowsHelloResult;
    public sealed record Unavailable : WindowsHelloResult;
    public sealed record Failed(string Message) : WindowsHelloResult;
}

public static class WindowsHelloService
{
    public static async Task<bool> IsAvailableAsync()
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            return availability == UserConsentVerifierAvailability.Available;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> IsKeyCredentialSupportedAsync()
    {
        try
        {
            return await KeyCredentialManager.IsSupportedAsync();
        }
        catch
        {
            return false;
        }
    }

    public static async Task<WindowsHelloResult> VerifyUserAsync(string prompt)
    {
        try
        {
            var availability = await UserConsentVerifier.CheckAvailabilityAsync();
            if (availability == UserConsentVerifierAvailability.DeviceBusy)
            {
                return new WindowsHelloResult.Failed("Windows Hello is busy. Try again.");
            }

            if (availability != UserConsentVerifierAvailability.Available)
            {
                return new WindowsHelloResult.Unavailable();
            }

            var result = await UserConsentVerifier.RequestVerificationAsync(prompt);
            return result switch
            {
                UserConsentVerificationResult.Verified => new WindowsHelloResult.Success(),
                UserConsentVerificationResult.Canceled => new WindowsHelloResult.Cancelled(),
                UserConsentVerificationResult.DeviceNotPresent
                    or UserConsentVerificationResult.NotConfiguredForUser
                    or UserConsentVerificationResult.DisabledByPolicy => new WindowsHelloResult.Unavailable(),
                UserConsentVerificationResult.DeviceBusy => new WindowsHelloResult.Failed("Windows Hello is busy. Try again."),
                UserConsentVerificationResult.RetriesExhausted =>
                    new WindowsHelloResult.Failed("Too many Windows Hello attempts. Try again."),
                _ => new WindowsHelloResult.Failed("Windows Hello verification failed."),
            };
        }
        catch (OperationCanceledException)
        {
            return new WindowsHelloResult.Cancelled();
        }
        catch (Exception ex)
        {
            return new WindowsHelloResult.Failed($"Windows Hello verification failed: {ex.Message}");
        }
    }
}
