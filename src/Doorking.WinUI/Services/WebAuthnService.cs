using System.Runtime.InteropServices;
using System.Text.Json;
using Doorking.Core.Helpers;
using WinRT.Interop;

namespace Doorking.WinUI.Services;

public sealed class WebAuthnException : Exception
{
    public WebAuthnException(
        string message,
        int hResultCode = 0,
        bool isCancelled = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        HResultCode = hResultCode;
        IsCancelled = isCancelled;
    }

    public int HResultCode { get; }

    public bool IsCancelled { get; }
}

/// <summary>
/// Native Windows Hello / WebAuthn (<c>webauthn.dll</c>) bridge for passkey registration,
/// passwordless passkey sign-in, and passkey step-up confirmation on Windows 10 1903+ / Windows 11
/// (<c>x64</c> and <c>ARM64</c>).
/// </summary>
public static class WebAuthnService
{
    private const uint WebAuthnRpEntityInformationCurrentVersion = 1;
    private const uint WebAuthnUserEntityInformationCurrentVersion = 1;
    private const uint WebAuthnClientDataCurrentVersion = 1;
    private const uint WebAuthnCoseCredentialParameterCurrentVersion = 1;
    private const uint WebAuthnCredentialExCurrentVersion = 1;
    private const uint WebAuthnMakeCredentialOptionsVersion3 = 3;
    private const uint WebAuthnMakeCredentialOptionsVersion4 = 4;
    private const uint WebAuthnGetAssertionOptionsVersion4 = 4;

    private const string HashAlgorithmSha256 = "SHA-256";
    private const string CredentialTypePublicKey = "public-key";

    private const uint AttachmentAny = 0;
    private const uint AttachmentPlatform = 1;
    private const uint AttachmentCrossPlatform = 2;

    private const uint UserVerificationAny = 0;
    private const uint UserVerificationRequired = 1;
    private const uint UserVerificationPreferred = 2;
    private const uint UserVerificationDiscouraged = 3;

    private const uint AttestationAny = 0;
    private const uint AttestationNone = 1;
    private const uint AttestationIndirect = 2;
    private const uint AttestationDirect = 3;

    private const uint EnterpriseAttestationNone = 0;
    private const uint LargeBlobSupportNone = 0;

    private const int HResultErrorCancelled = unchecked((int)0x800704C7);
    private const int HResultNteUserCancelled = unchecked((int)0x80090036);
    private const int HResultNteExists = unchecked((int)0x8009000F);
    private const int HResultNteNotFound = unchecked((int)0x80090011);
    private const int HResultNteNotSupported = unchecked((int)0x80090029);
    private const int HResultNteDeviceNotReady = unchecked((int)0x80090030);
    private const int HResultErrorNotSupported = unchecked((int)0x80070032);
    private const int HResultErrorTimeout = unchecked((int)0x800705B4);

    public static IntPtr GetMainWindowHandle()
    {
        var window = App.CurrentApp.MainWindow;
        return window is null ? IntPtr.Zero : WindowNative.GetWindowHandle(window);
    }

    public static uint GetApiVersion()
    {
        try
        {
            return WebAuthNGetApiVersionNumber();
        }
        catch (DllNotFoundException)
        {
            return 0;
        }
        catch (EntryPointNotFoundException)
        {
            return 0;
        }
    }

    public static bool IsAvailable() => GetApiVersion() >= 1;

    public static bool IsPlatformAuthenticatorAvailable()
    {
        if (!IsAvailable())
        {
            return false;
        }

        try
        {
            var hr = WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(out var available);
            return hr >= 0 && available;
        }
        catch
        {
            return false;
        }
    }

    public static Task<JsonElement> MakeCredentialAsync(
        IntPtr hwnd,
        string origin,
        JsonElement creationOptions,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        var parsed = WebAuthnPayloadHelper.ParseRegistrationOptions(creationOptions);
        var clientDataBytes = WebAuthnPayloadHelper.BuildClientDataJsonBytes(
            WebAuthnPayloadHelper.ClientDataTypeCreate,
            parsed.Challenge,
            origin);

        return Task.Run(() => MakeCredentialCore(hwnd, parsed, clientDataBytes, ct), ct);
    }

    public static Task<JsonElement> GetAssertionAsync(
        IntPtr hwnd,
        string origin,
        JsonElement requestOptions,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        if (requestOptions.ValueKind != JsonValueKind.Object
            || !requestOptions.TryGetProperty("rpId", out var rpId)
            || rpId.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(rpId.GetString()))
        {
            throw new InvalidOperationException("The server did not provide a valid passkey relying party ID (rpId).");
        }

        var parsed = WebAuthnPayloadHelper.ParseAssertionOptions(requestOptions);
        var clientDataBytes = WebAuthnPayloadHelper.BuildClientDataJsonBytes(
            WebAuthnPayloadHelper.ClientDataTypeGet,
            parsed.Challenge,
            origin);

        return Task.Run(() => GetAssertionCore(hwnd, parsed, clientDataBytes, ct), ct);
    }

    private static JsonElement MakeCredentialCore(
        IntPtr hwnd,
        ParsedWebAuthnRegistrationOptions parsed,
        byte[] clientDataBytes,
        CancellationToken ct)
    {
        var apiVersion = GetApiVersion();
        if (apiVersion < 1)
        {
            throw new WebAuthnException("Windows Hello / WebAuthn is not available on this device.");
        }

        ct.ThrowIfCancellationRequested();

        using var mem = new UnmanagedMemoryScope();
        CancellationTokenRegistration cancelRegistration = default;
        var attestationPtr = IntPtr.Zero;

        try
        {
            var rpInfo = new WebAuthnRpEntityInformation
            {
                dwVersion = WebAuthnRpEntityInformationCurrentVersion,
                pwszId = parsed.RpId,
                pwszName = parsed.RpName,
                pwszIcon = parsed.RpIcon,
            };

            var userIdPtr = mem.AllocBytes(parsed.UserId);
            var userInfo = new WebAuthnUserEntityInformation
            {
                dwVersion = WebAuthnUserEntityInformationCurrentVersion,
                cbId = (uint)parsed.UserId.Length,
                pbId = userIdPtr,
                pwszName = parsed.UserName,
                pwszIcon = null,
                pwszDisplayName = parsed.UserDisplayName,
            };

            var coseParamsPtr = AllocateCoseParameters(mem, parsed.PubKeyCredParamAlgs);
            var coseParams = new WebAuthnCoseCredentialParameters
            {
                cCredentialParameters = (uint)parsed.PubKeyCredParamAlgs.Count,
                pCredentialParameters = coseParamsPtr,
            };

            var clientDataPtr = mem.AllocBytes(clientDataBytes);
            var clientData = new WebAuthnClientData
            {
                dwVersion = WebAuthnClientDataCurrentVersion,
                cbClientDataJSON = (uint)clientDataBytes.Length,
                pbClientDataJSON = clientDataPtr,
                pwszHashAlgId = HashAlgorithmSha256,
            };

            var excludeListPtr = AllocateCredentialList(mem, parsed.ExcludeCredentials);
            var cancellationIdPtr = TrySetupCancellation(mem, ct, out cancelRegistration);

            var attachment = MapAttachment(parsed.AuthenticatorAttachment);
            var userVerification = MapUserVerification(parsed.UserVerification);
            var attestation = MapAttestation(parsed.Attestation);
            var requireResidentKey = parsed.RequireResidentKey ? 1 : 0;
            var preferResidentKey = parsed.RequireResidentKey
                || string.Equals(parsed.ResidentKey, "preferred", StringComparison.OrdinalIgnoreCase)
                ? 1
                : 0;

            int hr;
            if (apiVersion >= 3)
            {
                var optionsV4 = new WebAuthnAuthenticatorMakeCredentialOptionsV4
                {
                    dwVersion = WebAuthnMakeCredentialOptionsVersion4,
                    dwTimeoutMilliseconds = parsed.TimeoutMilliseconds,
                    CredentialList = default,
                    Extensions = default,
                    dwAuthenticatorAttachment = attachment,
                    bRequireResidentKey = requireResidentKey,
                    dwUserVerificationRequirement = userVerification,
                    dwAttestationConveyancePreference = attestation,
                    dwFlags = 0,
                    pCancellationId = cancellationIdPtr,
                    pExcludeCredentialList = excludeListPtr,
                    dwEnterpriseAttestation = EnterpriseAttestationNone,
                    dwLargeBlobSupport = LargeBlobSupportNone,
                    bPreferResidentKey = preferResidentKey,
                };

                hr = WebAuthNAuthenticatorMakeCredentialV4(
                    hwnd,
                    in rpInfo,
                    in userInfo,
                    in coseParams,
                    in clientData,
                    in optionsV4,
                    out attestationPtr);
            }
            else
            {
                var optionsV3 = new WebAuthnAuthenticatorMakeCredentialOptionsV3
                {
                    dwVersion = WebAuthnMakeCredentialOptionsVersion3,
                    dwTimeoutMilliseconds = parsed.TimeoutMilliseconds,
                    CredentialList = default,
                    Extensions = default,
                    dwAuthenticatorAttachment = attachment,
                    bRequireResidentKey = requireResidentKey,
                    dwUserVerificationRequirement = userVerification,
                    dwAttestationConveyancePreference = attestation,
                    dwFlags = 0,
                    pCancellationId = cancellationIdPtr,
                    pExcludeCredentialList = excludeListPtr,
                };

                hr = WebAuthNAuthenticatorMakeCredentialV3(
                    hwnd,
                    in rpInfo,
                    in userInfo,
                    in coseParams,
                    in clientData,
                    in optionsV3,
                    out attestationPtr);
            }

            ThrowIfFailed(hr, "Passkey registration");
            if (attestationPtr == IntPtr.Zero)
            {
                throw new WebAuthnException("Windows WebAuthn returned an empty attestation response.");
            }

            var returnedVersion = unchecked((uint)Marshal.ReadInt32(attestationPtr));
            byte[] credentialId;
            byte[] attestationObject;
            byte[] authenticatorData;
            uint usedTransport = 0;

            if (returnedVersion >= 3)
            {
                var nativeV3 = Marshal.PtrToStructure<WebAuthnCredentialAttestationV3>(attestationPtr);
                credentialId = CopyBytes(nativeV3.pbCredentialId, nativeV3.cbCredentialId);
                attestationObject = CopyBytes(nativeV3.pbAttestationObject, nativeV3.cbAttestationObject);
                authenticatorData = CopyBytes(nativeV3.pbAuthenticatorData, nativeV3.cbAuthenticatorData);
                usedTransport = nativeV3.dwUsedTransport;
            }
            else
            {
                var nativeV1 = Marshal.PtrToStructure<WebAuthnCredentialAttestationV1>(attestationPtr);
                credentialId = CopyBytes(nativeV1.pbCredentialId, nativeV1.cbCredentialId);
                attestationObject = CopyBytes(nativeV1.pbAttestationObject, nativeV1.cbAttestationObject);
                authenticatorData = CopyBytes(nativeV1.pbAuthenticatorData, nativeV1.cbAuthenticatorData);
            }

            var transports = WebAuthnPayloadHelper.DecodeTransportsMask(usedTransport);
            var responseAttachment = ResolveAttachmentFromTransport(usedTransport);

            return WebAuthnPayloadHelper.BuildRegistrationResponseJson(
                credentialId: credentialId,
                clientDataJsonBytes: clientDataBytes,
                attestationObject: attestationObject,
                authenticatorData: authenticatorData.Length > 0 ? authenticatorData : null,
                transports: transports.Count > 0 ? transports : null,
                authenticatorAttachment: responseAttachment);
        }
        finally
        {
            cancelRegistration.Dispose();
            if (attestationPtr != IntPtr.Zero)
            {
                WebAuthNFreeCredentialAttestation(attestationPtr);
            }
        }
    }

    private static JsonElement GetAssertionCore(
        IntPtr hwnd,
        ParsedWebAuthnAssertionOptions parsed,
        byte[] clientDataBytes,
        CancellationToken ct)
    {
        if (GetApiVersion() < 1)
        {
            throw new WebAuthnException("Windows Hello / WebAuthn is not available on this device.");
        }

        ct.ThrowIfCancellationRequested();

        using var mem = new UnmanagedMemoryScope();
        CancellationTokenRegistration cancelRegistration = default;
        var assertionPtr = IntPtr.Zero;

        try
        {
            var clientDataPtr = mem.AllocBytes(clientDataBytes);
            var clientData = new WebAuthnClientData
            {
                dwVersion = WebAuthnClientDataCurrentVersion,
                cbClientDataJSON = (uint)clientDataBytes.Length,
                pbClientDataJSON = clientDataPtr,
                pwszHashAlgId = HashAlgorithmSha256,
            };

            var allowListPtr = AllocateCredentialList(mem, parsed.AllowCredentials);
            var cancellationIdPtr = TrySetupCancellation(mem, ct, out cancelRegistration);

            var u2fFlagPtr = IntPtr.Zero;
            if (!string.IsNullOrWhiteSpace(parsed.U2fAppId))
            {
                u2fFlagPtr = mem.AllocHGlobal(sizeof(int));
                Marshal.WriteInt32(u2fFlagPtr, 0);
            }

            var options = new WebAuthnAuthenticatorGetAssertionOptions
            {
                dwVersion = WebAuthnGetAssertionOptionsVersion4,
                dwTimeoutMilliseconds = parsed.TimeoutMilliseconds,
                CredentialList = default,
                Extensions = default,
                dwAuthenticatorAttachment = AttachmentAny,
                dwUserVerificationRequirement = MapUserVerification(parsed.UserVerification),
                dwFlags = 0,
                pwszU2fAppId = parsed.U2fAppId,
                pbU2fAppId = u2fFlagPtr,
                pCancellationId = cancellationIdPtr,
                pAllowCredentialList = allowListPtr,
            };

            var hr = WebAuthNAuthenticatorGetAssertion(
                hwnd,
                parsed.RpId,
                in clientData,
                in options,
                out assertionPtr);

            ThrowIfFailed(hr, "Passkey verification");
            if (assertionPtr == IntPtr.Zero)
            {
                throw new WebAuthnException("Windows WebAuthn returned an empty assertion response.");
            }

            var native = Marshal.PtrToStructure<WebAuthnAssertion>(assertionPtr);
            var credentialId = CopyBytes(native.Credential.pbId, native.Credential.cbId);
            var authenticatorData = CopyBytes(native.pbAuthenticatorData, native.cbAuthenticatorData);
            var signature = CopyBytes(native.pbSignature, native.cbSignature);
            var userHandle = CopyBytes(native.pbUserId, native.cbUserId);

            return WebAuthnPayloadHelper.BuildAuthenticationResponseJson(
                credentialId: credentialId,
                clientDataJsonBytes: clientDataBytes,
                authenticatorData: authenticatorData,
                signature: signature,
                userHandle: userHandle.Length > 0 ? userHandle : null);
        }
        finally
        {
            cancelRegistration.Dispose();
            if (assertionPtr != IntPtr.Zero)
            {
                WebAuthNFreeAssertion(assertionPtr);
            }
        }
    }

    private static IntPtr AllocateCoseParameters(UnmanagedMemoryScope mem, IReadOnlyList<int> algs)
    {
        var itemSize = Marshal.SizeOf<WebAuthnCoseCredentialParameter>();
        var arrayPtr = mem.AllocHGlobal(itemSize * algs.Count);
        var publicKeyTypePtr = mem.AllocCoTaskMemString(CredentialTypePublicKey);

        for (var i = 0; i < algs.Count; i++)
        {
            var entry = new WebAuthnCoseCredentialParameter
            {
                dwVersion = WebAuthnCoseCredentialParameterCurrentVersion,
                pwszCredentialType = publicKeyTypePtr,
                lAlg = algs[i],
            };
            Marshal.StructureToPtr(entry, IntPtr.Add(arrayPtr, i * itemSize), fDeleteOld: false);
        }

        return arrayPtr;
    }

    private static IntPtr AllocateCredentialList(
        UnmanagedMemoryScope mem,
        IReadOnlyList<ParsedWebAuthnCredentialDescriptor> credentials)
    {
        if (credentials.Count == 0)
        {
            return IntPtr.Zero;
        }

        var pointerArray = mem.AllocHGlobal(IntPtr.Size * credentials.Count);
        var credExSize = Marshal.SizeOf<WebAuthnCredentialEx>();

        for (var i = 0; i < credentials.Count; i++)
        {
            var cred = credentials[i];
            var credEx = new WebAuthnCredentialEx
            {
                dwVersion = WebAuthnCredentialExCurrentVersion,
                cbId = (uint)cred.Id.Length,
                pbId = mem.AllocBytes(cred.Id),
                pwszCredentialType = mem.AllocCoTaskMemString(
                    string.IsNullOrWhiteSpace(cred.Type) ? CredentialTypePublicKey : cred.Type),
                dwTransports = WebAuthnPayloadHelper.EncodeTransportsMask(cred.Transports),
            };

            var credPtr = mem.AllocHGlobal(credExSize);
            Marshal.StructureToPtr(credEx, credPtr, fDeleteOld: false);
            Marshal.WriteIntPtr(pointerArray, i * IntPtr.Size, credPtr);
        }

        var listStruct = new WebAuthnCredentialList
        {
            cCredentials = (uint)credentials.Count,
            ppCredentials = pointerArray,
        };
        var listPtr = mem.AllocHGlobal(Marshal.SizeOf<WebAuthnCredentialList>());
        Marshal.StructureToPtr(listStruct, listPtr, fDeleteOld: false);
        return listPtr;
    }

    private static IntPtr TrySetupCancellation(
        UnmanagedMemoryScope mem,
        CancellationToken ct,
        out CancellationTokenRegistration registration)
    {
        registration = default;
        if (!ct.CanBeCanceled)
        {
            return IntPtr.Zero;
        }

        try
        {
            var hr = WebAuthNGetCancellationId(out var cancelGuid);
            if (hr < 0 || cancelGuid == Guid.Empty)
            {
                return IntPtr.Zero;
            }

            var guidBytes = cancelGuid.ToByteArray();
            var ptr = mem.AllocBytes(guidBytes);
            registration = ct.Register(() =>
            {
                try
                {
                    _ = WebAuthNCancelCurrentOperation(in cancelGuid);
                }
                catch
                {
                    // Ignore native cancellation cleanup failures.
                }
            });
            return ptr;
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static byte[] CopyBytes(IntPtr source, uint length)
    {
        if (source == IntPtr.Zero || length == 0)
        {
            return [];
        }

        var managed = new byte[length];
        Marshal.Copy(source, managed, 0, checked((int)length));
        return managed;
    }

    private static uint MapAttachment(string? attachment) =>
        attachment?.Trim().ToLowerInvariant() switch
        {
            "platform" => AttachmentPlatform,
            "cross-platform" => AttachmentCrossPlatform,
            _ => AttachmentAny,
        };

    private static uint MapUserVerification(string? uv) =>
        uv?.Trim().ToLowerInvariant() switch
        {
            "required" => UserVerificationRequired,
            "preferred" => UserVerificationPreferred,
            "discouraged" => UserVerificationDiscouraged,
            _ => UserVerificationAny,
        };

    private static uint MapAttestation(string? attestation) =>
        attestation?.Trim().ToLowerInvariant() switch
        {
            "none" => AttestationNone,
            "indirect" => AttestationIndirect,
            "direct" => AttestationDirect,
            _ => AttestationAny,
        };

    private static string? ResolveAttachmentFromTransport(uint usedTransport)
    {
        if ((usedTransport & WebAuthnPayloadHelper.TransportInternal) != 0)
        {
            return "platform";
        }

        if ((usedTransport & (WebAuthnPayloadHelper.TransportUsb
            | WebAuthnPayloadHelper.TransportNfc
            | WebAuthnPayloadHelper.TransportBle
            | WebAuthnPayloadHelper.TransportHybrid)) != 0)
        {
            return "cross-platform";
        }

        return null;
    }

    private static void ThrowIfFailed(int hr, string operation)
    {
        if (hr >= 0)
        {
            return;
        }

        if (hr == HResultErrorCancelled || hr == HResultNteUserCancelled)
        {
            throw new WebAuthnException($"{operation} was cancelled.", hr, isCancelled: true);
        }

        var message = hr switch
        {
            HResultNteExists => "A passkey for this account is already registered on this device.",
            HResultNteNotFound => "No matching passkey was found on this device.",
            HResultNteNotSupported or HResultErrorNotSupported => "Passkeys are not supported by this device or security key.",
            HResultNteDeviceNotReady => "The security key or Windows Hello authenticator is not ready.",
            HResultErrorTimeout => $"{operation} timed out. Please try again.",
            _ => $"{operation} failed (Windows WebAuthn error 0x{unchecked((uint)hr):X8}).",
        };

        throw new WebAuthnException(message, hr);
    }

    private sealed class UnmanagedMemoryScope : IDisposable
    {
        private readonly List<IntPtr> _hGlobals = [];
        private readonly List<IntPtr> _coTaskMemStrings = [];

        public IntPtr AllocHGlobal(int size)
        {
            var ptr = Marshal.AllocHGlobal(size);
            _hGlobals.Add(ptr);
            return ptr;
        }

        public IntPtr AllocBytes(byte[] bytes)
        {
            if (bytes.Length == 0)
            {
                return IntPtr.Zero;
            }

            var ptr = AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            return ptr;
        }

        public IntPtr AllocCoTaskMemString(string value)
        {
            var ptr = Marshal.StringToCoTaskMemUni(value);
            _coTaskMemStrings.Add(ptr);
            return ptr;
        }

        public void Dispose()
        {
            for (var i = _coTaskMemStrings.Count - 1; i >= 0; i--)
            {
                Marshal.FreeCoTaskMem(_coTaskMemStrings[i]);
            }

            _coTaskMemStrings.Clear();

            for (var i = _hGlobals.Count - 1; i >= 0; i--)
            {
                Marshal.FreeHGlobal(_hGlobals[i]);
            }

            _hGlobals.Clear();
        }
    }

    // --- Native Microsoft webauthn.h ABI Structs (x64 & ARM64) ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnRpEntityInformation
    {
        public uint dwVersion;
        public string pwszId;
        public string pwszName;
        public string? pwszIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnUserEntityInformation
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public string pwszName;
        public string? pwszIcon;
        public string pwszDisplayName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnClientData
    {
        public uint dwVersion;
        public uint cbClientDataJSON;
        public IntPtr pbClientDataJSON;
        public string pwszHashAlgId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCoseCredentialParameter
    {
        public uint dwVersion;
        public IntPtr pwszCredentialType;
        public int lAlg;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCoseCredentialParameters
    {
        public uint cCredentialParameters;
        public IntPtr pCredentialParameters;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredential
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public IntPtr pwszCredentialType;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredentials
    {
        public uint cCredentials;
        public IntPtr pCredentials;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnExtensions
    {
        public uint cExtensions;
        public IntPtr pExtensions;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredentialEx
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public IntPtr pwszCredentialType;
        public uint dwTransports;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredentialList
    {
        public uint cCredentials;
        public IntPtr ppCredentials;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnAuthenticatorMakeCredentialOptionsV3
    {
        public uint dwVersion;
        public uint dwTimeoutMilliseconds;
        public WebAuthnCredentials CredentialList;
        public WebAuthnExtensions Extensions;
        public uint dwAuthenticatorAttachment;
        public int bRequireResidentKey;
        public uint dwUserVerificationRequirement;
        public uint dwAttestationConveyancePreference;
        public uint dwFlags;
        public IntPtr pCancellationId;
        public IntPtr pExcludeCredentialList;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnAuthenticatorMakeCredentialOptionsV4
    {
        public uint dwVersion;
        public uint dwTimeoutMilliseconds;
        public WebAuthnCredentials CredentialList;
        public WebAuthnExtensions Extensions;
        public uint dwAuthenticatorAttachment;
        public int bRequireResidentKey;
        public uint dwUserVerificationRequirement;
        public uint dwAttestationConveyancePreference;
        public uint dwFlags;
        public IntPtr pCancellationId;
        public IntPtr pExcludeCredentialList;
        public uint dwEnterpriseAttestation;
        public uint dwLargeBlobSupport;
        public int bPreferResidentKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnAuthenticatorGetAssertionOptions
    {
        public uint dwVersion;
        public uint dwTimeoutMilliseconds;
        public WebAuthnCredentials CredentialList;
        public WebAuthnExtensions Extensions;
        public uint dwAuthenticatorAttachment;
        public uint dwUserVerificationRequirement;
        public uint dwFlags;
        public string? pwszU2fAppId;
        public IntPtr pbU2fAppId;
        public IntPtr pCancellationId;
        public IntPtr pAllowCredentialList;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredentialAttestationV1
    {
        public uint dwVersion;
        public IntPtr pwszFormatType;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbAttestation;
        public IntPtr pbAttestation;
        public uint dwAttestationDecodeType;
        public IntPtr pvAttestationDecode;
        public uint cbAttestationObject;
        public IntPtr pbAttestationObject;
        public uint cbCredentialId;
        public IntPtr pbCredentialId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnCredentialAttestationV3
    {
        public uint dwVersion;
        public IntPtr pwszFormatType;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbAttestation;
        public IntPtr pbAttestation;
        public uint dwAttestationDecodeType;
        public IntPtr pvAttestationDecode;
        public uint cbAttestationObject;
        public IntPtr pbAttestationObject;
        public uint cbCredentialId;
        public IntPtr pbCredentialId;
        public WebAuthnExtensions Extensions;
        public uint dwUsedTransport;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WebAuthnAssertion
    {
        public uint dwVersion;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbSignature;
        public IntPtr pbSignature;
        public WebAuthnCredential Credential;
        public uint cbUserId;
        public IntPtr pbUserId;
    }

    // --- Native P/Invoke Entry Points ---

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern uint WebAuthNGetApiVersionNumber();

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(
        [MarshalAs(UnmanagedType.Bool)] out bool isUserVerifyingPlatformAuthenticatorAvailable);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNGetCancellationId(out Guid cancellationId);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNCancelCurrentOperation(in Guid cancellationId);

    [DllImport("webauthn.dll", EntryPoint = "WebAuthNAuthenticatorMakeCredential", ExactSpelling = true)]
    private static extern int WebAuthNAuthenticatorMakeCredentialV3(
        IntPtr hWnd,
        in WebAuthnRpEntityInformation pRpInformation,
        in WebAuthnUserEntityInformation pUserInformation,
        in WebAuthnCoseCredentialParameters pPubKeyCredParams,
        in WebAuthnClientData pWebAuthNClientData,
        in WebAuthnAuthenticatorMakeCredentialOptionsV3 pWebAuthNMakeCredentialOptions,
        out IntPtr ppWebAuthNCredentialAttestation);

    [DllImport("webauthn.dll", EntryPoint = "WebAuthNAuthenticatorMakeCredential", ExactSpelling = true)]
    private static extern int WebAuthNAuthenticatorMakeCredentialV4(
        IntPtr hWnd,
        in WebAuthnRpEntityInformation pRpInformation,
        in WebAuthnUserEntityInformation pUserInformation,
        in WebAuthnCoseCredentialParameters pPubKeyCredParams,
        in WebAuthnClientData pWebAuthNClientData,
        in WebAuthnAuthenticatorMakeCredentialOptionsV4 pWebAuthNMakeCredentialOptions,
        out IntPtr ppWebAuthNCredentialAttestation);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern int WebAuthNAuthenticatorGetAssertion(
        IntPtr hWnd,
        [MarshalAs(UnmanagedType.LPWStr)] string pwszRpId,
        in WebAuthnClientData pWebAuthNClientData,
        in WebAuthnAuthenticatorGetAssertionOptions pWebAuthNGetAssertionOptions,
        out IntPtr ppWebAuthNAssertion);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern void WebAuthNFreeCredentialAttestation(IntPtr pWebAuthNCredentialAttestation);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    private static extern void WebAuthNFreeAssertion(IntPtr pWebAuthNAssertion);
}
