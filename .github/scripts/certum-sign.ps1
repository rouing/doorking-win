[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string[]]$Path,

    [switch]$SelfTest,

    [string]$Email = $(if (-not [string]::IsNullOrWhiteSpace($env:CERTUM_EMAIL)) { $env:CERTUM_EMAIL } else { $env:CERTUM_USERNAME }),

    [string]$OtpInput = $(if (-not [string]::IsNullOrWhiteSpace($env:CERTUM_OTP)) { $env:CERTUM_OTP } elseif (-not [string]::IsNullOrWhiteSpace($env:CERTUM_TOTP_SECRET)) { $env:CERTUM_TOTP_SECRET } else { $env:CERTUM_OTP_URI }),

    [string]$CertSha256 = $env:CERTUM_CERT_SHA256,

    [string]$CertSha1 = $env:CERTUM_CERT_SHA1,

    [string]$TimestampServer = $(if (-not [string]::IsNullOrWhiteSpace($env:CERTUM_TIMESTAMP_SERVER)) { $env:CERTUM_TIMESTAMP_SERVER } else { 'http://time.certum.pl' }),

    [string]$IntermediateUrl = $(if (-not [string]::IsNullOrWhiteSpace($env:CERTUM_INTERMEDIATE_URL)) { $env:CERTUM_INTERMEDIATE_URL } else { 'https://repository.certum.pl/ccsca2021.cer' }),

    [string]$Description = 'DoorKing Gate Manager',

    [string]$DescriptionUrl = 'https://github.com/rouing/doorking-win'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $false

$SimplySignExePath = 'C:\Program Files\Certum\SimplySign Desktop\SimplySignDesktop.exe'
$SimplySignVersion = '9.4.3.90'
$SimplySignMsiUrl = "https://files.certum.eu/software/SimplySignDesktop/Windows/$SimplySignVersion/SimplySignDesktop-$SimplySignVersion-64-bit-en.msi"
$SimplySignMsiSha256 = 'CE2B38EF0124A574BC08E5558726099CAAC79A7C58B8D3D712F629371FE1BCB7'

if (-not ('CertumSigning.Totp' -as [type])) {
    Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CertumSigning
{
    public static class Totp
    {
        private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static byte[] DecodeBase32(string secret)
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                throw new FormatException("TOTP secret is empty.");
            }

            var cleaned = new StringBuilder(secret.Length);
            for (int i = 0; i < secret.Length; i++)
            {
                char ch = secret[i];
                if (char.IsWhiteSpace(ch) || ch == '-' || ch == '=')
                {
                    continue;
                }
                cleaned.Append(char.ToUpperInvariant(ch));
            }

            if (cleaned.Length == 0)
            {
                throw new FormatException("TOTP secret contains no Base32 characters.");
            }

            int outputLength = (cleaned.Length * 5) / 8;
            if (outputLength == 0)
            {
                throw new FormatException("TOTP secret is too short to decode.");
            }

            byte[] output = new byte[outputLength];
            int bitBuffer = 0;
            int bitCount = 0;
            int outIndex = 0;

            for (int i = 0; i < cleaned.Length; i++)
            {
                int val = Base32Alphabet.IndexOf(cleaned[i]);
                if (val < 0)
                {
                    throw new FormatException("Invalid Base32 character in TOTP secret.");
                }

                bitBuffer = (bitBuffer << 5) | val;
                bitCount += 5;

                if (bitCount >= 8)
                {
                    bitCount -= 8;
                    output[outIndex++] = (byte)((bitBuffer >> bitCount) & 0xFF);
                }
            }

            return output;
        }

        public static string At(string secret, int digits, int period, string algorithm, long unixSeconds)
        {
            if (digits < 1 || digits > 9)
            {
                throw new ArgumentOutOfRangeException(nameof(digits), "TOTP digits must be between 1 and 9.");
            }
            if (period <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(period), "TOTP period must be positive.");
            }
            if (unixSeconds < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(unixSeconds), "Unix timestamp must be non-negative.");
            }

            string normalizedAlg = string.IsNullOrWhiteSpace(algorithm)
                ? "SHA256"
                : algorithm.Trim().ToUpperInvariant();

            byte[] key = DecodeBase32(secret);
            try
            {
                ulong counter = (ulong)(unixSeconds / period);
                byte[] counterBytes = new byte[8];
                for (int i = 7; i >= 0; i--)
                {
                    counterBytes[i] = (byte)(counter & 0xFFUL);
                    counter >>= 8;
                }

                byte[] hash;
                using (HMAC hmac = CreateHmac(normalizedAlg, key))
                {
                    hash = hmac.ComputeHash(counterBytes);
                }

                int offset = hash[hash.Length - 1] & 0x0F;
                int binary =
                    ((hash[offset] & 0x7F) << 24) |
                    ((hash[offset + 1] & 0xFF) << 16) |
                    ((hash[offset + 2] & 0xFF) << 8) |
                    (hash[offset + 3] & 0xFF);

                long mod = 1;
                for (int i = 0; i < digits; i++)
                {
                    mod *= 10;
                }

                long otp = binary % mod;
                return otp.ToString("D" + digits, CultureInfo.InvariantCulture);
            }
            finally
            {
                Array.Clear(key, 0, key.Length);
            }
        }

        public static string Now(string secret, int digits = 6, int period = 30, string algorithm = "SHA256")
        {
            long unixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return At(secret, digits, period, algorithm, unixSeconds);
        }

        public static int SecondsRemaining(int period = 30)
        {
            if (period <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(period), "TOTP period must be positive.");
            }

            long unixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return (int)(period - (unixSeconds % period));
        }

        private static HMAC CreateHmac(string algorithm, byte[] key)
        {
            switch (algorithm)
            {
                case "SHA1":
                    return new HMACSHA1(key);
                case "SHA256":
                    return new HMACSHA256(key);
                case "SHA512":
                    return new HMACSHA512(key);
                default:
                    throw new ArgumentException("Unsupported TOTP algorithm '" + algorithm + "'. Allowed: SHA1, SHA256, SHA512.", nameof(algorithm));
            }
        }
    }
}
'@
}

function Parse-OtpInput {
    param(
        [string]$RawInput
    )

    if ([string]::IsNullOrWhiteSpace($RawInput)) {
        throw 'Certum OTP secret/URI is missing. Set CERTUM_OTP, CERTUM_TOTP_SECRET, or CERTUM_OTP_URI (or pass -OtpInput).'
    }

    $trimmed = $RawInput.Trim()
    $secret = ''
    $digits = 6
    $period = 30
    $algorithm = 'SHA256'

    if ($trimmed.StartsWith('otpauth://', [System.StringComparison]::OrdinalIgnoreCase)) {
        try {
            $uri = [Uri]::new($trimmed)
        } catch {
            throw 'Invalid otpauth:// URI format.'
        }

        if ($uri.Host -and -not $uri.Host.Equals('totp', [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Unsupported otpauth type '$($uri.Host)'. Only 'totp' is supported."
        }

        $queryParams = @{}
        $rawQuery = $uri.Query.TrimStart('?')
        if (-not [string]::IsNullOrEmpty($rawQuery)) {
            foreach ($pair in ($rawQuery -split '&')) {
                if ([string]::IsNullOrEmpty($pair)) {
                    continue
                }
                $eqIndex = $pair.IndexOf('=')
                if ($eqIndex -lt 0) {
                    $k = [Uri]::UnescapeDataString($pair -replace '\+', ' ').ToLowerInvariant()
                    $queryParams[$k] = ''
                } else {
                    $k = [Uri]::UnescapeDataString($pair.Substring(0, $eqIndex) -replace '\+', ' ').ToLowerInvariant()
                    $v = [Uri]::UnescapeDataString($pair.Substring($eqIndex + 1) -replace '\+', ' ')
                    $queryParams[$k] = $v
                }
            }
        }

        if (-not $queryParams.ContainsKey('secret') -or [string]::IsNullOrWhiteSpace($queryParams['secret'])) {
            throw "otpauth:// URI is missing required 'secret' query parameter."
        }
        $secret = ($queryParams['secret'] -replace '[\s\-]', '').ToUpperInvariant()

        if ($queryParams.ContainsKey('digits') -and -not [string]::IsNullOrWhiteSpace($queryParams['digits'])) {
            $parsedDigits = 0
            if (-not [int]::TryParse($queryParams['digits'].Trim(), [ref]$parsedDigits) -or $parsedDigits -lt 1 -or $parsedDigits -gt 9) {
                throw "Invalid TOTP 'digits' parameter in otpauth:// URI."
            }
            $digits = $parsedDigits
        }

        if ($queryParams.ContainsKey('period') -and -not [string]::IsNullOrWhiteSpace($queryParams['period'])) {
            $parsedPeriod = 0
            if (-not [int]::TryParse($queryParams['period'].Trim(), [ref]$parsedPeriod) -or $parsedPeriod -le 0) {
                throw "Invalid TOTP 'period' parameter in otpauth:// URI."
            }
            $period = $parsedPeriod
        }

        if ($queryParams.ContainsKey('algorithm') -and -not [string]::IsNullOrWhiteSpace($queryParams['algorithm'])) {
            $algorithm = $queryParams['algorithm'].Trim().ToUpperInvariant()
            if ($algorithm -notin @('SHA1', 'SHA256', 'SHA512')) {
                throw "Unsupported TOTP algorithm '$algorithm'. Allowed: SHA1, SHA256, SHA512."
            }
        }
    } else {
        $secret = ($trimmed -replace '[\s\-]', '').ToUpperInvariant()
    }

    # Validate Base32 decoding eagerly without exposing secret material.
    $decoded = [CertumSigning.Totp]::DecodeBase32($secret)
    [Array]::Clear($decoded, 0, $decoded.Length)

    return [pscustomobject]@{
        Secret    = $secret
        Digits    = $digits
        Period    = $period
        Algorithm = $algorithm
    }
}

function Invoke-SelfTest {
    # RFC 6238 Appendix B test keys (ASCII "1234567890..." 20/32/64 bytes encoded as Base32)
    $keys = @{
        SHA1   = 'GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ'
        SHA256 = 'GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZA===='
        SHA512 = 'GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQGEZDGNA='
    }

    $vectors = @(
        @{ Time = [int64]59;          Alg = 'SHA1';   Expected = '94287082' }
        @{ Time = [int64]59;          Alg = 'SHA256'; Expected = '46119246' }
        @{ Time = [int64]59;          Alg = 'SHA512'; Expected = '90693936' }
        @{ Time = [int64]1111111109;  Alg = 'SHA1';   Expected = '07081804' }
        @{ Time = [int64]1111111109;  Alg = 'SHA256'; Expected = '68084774' }
        @{ Time = [int64]1111111109;  Alg = 'SHA512'; Expected = '25091201' }
        @{ Time = [int64]1111111111;  Alg = 'SHA1';   Expected = '14050471' }
        @{ Time = [int64]1111111111;  Alg = 'SHA256'; Expected = '67062674' }
        @{ Time = [int64]1111111111;  Alg = 'SHA512'; Expected = '99943326' }
        @{ Time = [int64]1234567890;  Alg = 'SHA1';   Expected = '89005924' }
        @{ Time = [int64]1234567890;  Alg = 'SHA256'; Expected = '91819424' }
        @{ Time = [int64]1234567890;  Alg = 'SHA512'; Expected = '93441116' }
        @{ Time = [int64]2000000000;  Alg = 'SHA1';   Expected = '69279037' }
        @{ Time = [int64]2000000000;  Alg = 'SHA256'; Expected = '90698825' }
        @{ Time = [int64]2000000000;  Alg = 'SHA512'; Expected = '38618901' }
        @{ Time = [int64]20000000000; Alg = 'SHA1';   Expected = '65353130' }
        @{ Time = [int64]20000000000; Alg = 'SHA256'; Expected = '77737706' }
        @{ Time = [int64]20000000000; Alg = 'SHA512'; Expected = '47863826' }
    )

    foreach ($vec in $vectors) {
        $actual = [CertumSigning.Totp]::At($keys[$vec.Alg], 8, 30, $vec.Alg, $vec.Time)
        if ($actual -ne $vec.Expected) {
            throw "RFC 6238 self-test failed for $($vec.Alg) at T=$($vec.Time): expected $($vec.Expected), got $actual."
        }
    }

    # Test Parse-OtpInput with bare Base32 seed (expects Certum defaults: SHA256/6/30)
    $bareParsed = Parse-OtpInput -RawInput '  gezd-gnbv gy3t-qojq  '
    if ($bareParsed.Secret -ne 'GEZDGNBVGY3TQOJQ' -or $bareParsed.Algorithm -ne 'SHA256' -or $bareParsed.Digits -ne 6 -or $bareParsed.Period -ne 30) {
        throw "Parse-OtpInput bare-seed test failed (got Alg=$($bareParsed.Algorithm), Digits=$($bareParsed.Digits), Period=$($bareParsed.Period))."
    }

    # Test Parse-OtpInput with explicit otpauth://totp/... URI parameters
    $uriParsed = Parse-OtpInput -RawInput 'otpauth://totp/Certum:test@example.com?secret=gezd-gnbv%20gy3t%20qojq&issuer=Certum&algorithm=SHA1&digits=8&period=60'
    if ($uriParsed.Secret -ne 'GEZDGNBVGY3TQOJQ' -or $uriParsed.Algorithm -ne 'SHA1' -or $uriParsed.Digits -ne 8 -or $uriParsed.Period -ne 60) {
        throw "Parse-OtpInput otpauth URI test failed (got Alg=$($uriParsed.Algorithm), Digits=$($uriParsed.Digits), Period=$($uriParsed.Period))."
    }

    # Test Parse-OtpInput with otpauth://totp/... URI using defaults
    $uriDefaultParsed = Parse-OtpInput -RawInput 'OTPAUTH://TOTP/Certum?secret=GEZDGNBVGY3TQOJQ'
    if ($uriDefaultParsed.Secret -ne 'GEZDGNBVGY3TQOJQ' -or $uriDefaultParsed.Algorithm -ne 'SHA256' -or $uriDefaultParsed.Digits -ne 6 -or $uriDefaultParsed.Period -ne 30) {
        throw "Parse-OtpInput otpauth defaults test failed (got Alg=$($uriDefaultParsed.Algorithm), Digits=$($uriDefaultParsed.Digits), Period=$($uriDefaultParsed.Period))."
    }

    # Sanity-check live helpers
    $rem = [CertumSigning.Totp]::SecondsRemaining(30)
    if ($rem -lt 1 -or $rem -gt 30) {
        throw "SecondsRemaining(30) returned out-of-range value: $rem."
    }
    $nowOtp = [CertumSigning.Totp]::Now($bareParsed.Secret, $bareParsed.Digits, $bareParsed.Period, $bareParsed.Algorithm)
    if ($nowOtp -notmatch '^\d{6}$') {
        throw 'Totp.Now() did not return a 6-digit numeric code.'
    }

    Write-Host "Self-test passed: $($vectors.Count)/$($vectors.Count) RFC 6238 Appendix B vectors and Parse-OtpInput checks succeeded."
}

function Invoke-DownloadWithRetry {
    param(
        [Parameter(Mandatory)]
        [string]$Uri,

        [Parameter(Mandatory)]
        [string]$OutFile,

        [int]$MaxAttempts = 3
    )

    for ($attempt = 1; $attempt -le $MaxAttempts; $attempt++) {
        try {
            Invoke-WebRequest -Uri $Uri -OutFile $OutFile
            return
        } catch {
            if ($attempt -ge $MaxAttempts) {
                throw "Failed to download '$Uri' after $MaxAttempts attempts: $($_.Exception.Message)"
            }
            Write-Warning "Download attempt $attempt/$MaxAttempts failed for '$Uri'; retrying in 5s..."
            Start-Sleep -Seconds 5
        }
    }
}

function Test-HasCodeSigningEku {
    param(
        [Parameter(Mandatory)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$Cert
    )

    foreach ($ext in $Cert.Extensions) {
        if ($ext -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
            foreach ($oid in $ext.EnhancedKeyUsages) {
                if ($oid.Value -eq '1.3.6.1.5.5.7.3.3') {
                    return $true
                }
            }
        }
    }
    return $false
}

function ConvertTo-CertMetadata {
    param(
        [Parameter(Mandatory)]
        [System.Security.Cryptography.X509Certificates.X509Certificate2]$Cert
    )

    $sha256 = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($Cert.RawData))
    $sha1 = ($Cert.Thumbprint -replace '[^0-9a-fA-F]', '').ToUpperInvariant()

    return [pscustomobject]@{
        Subject    = $Cert.Subject
        Issuer     = $Cert.Issuer
        Thumbprint = $sha1
        Sha256     = $sha256
        NotAfter   = $Cert.NotAfter
    }
}

function Find-SigningCertificate {
    param(
        [string]$Sha256,
        [string]$Sha1
    )

    $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
    try {
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
        $certs = @($store.Certificates)

        if (-not [string]::IsNullOrEmpty($Sha256)) {
            foreach ($c in $certs) {
                if (-not $c.HasPrivateKey) { continue }
                $hash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($c.RawData))
                if ($hash -eq $Sha256) {
                    return ConvertTo-CertMetadata -Cert $c
                }
            }
            return $null
        }

        if (-not [string]::IsNullOrEmpty($Sha1)) {
            foreach ($c in $certs) {
                if (-not $c.HasPrivateKey) { continue }
                $thumb = ($c.Thumbprint -replace '[^0-9a-fA-F]', '').ToUpperInvariant()
                if ($thumb -eq $Sha1) {
                    return ConvertTo-CertMetadata -Cert $c
                }
            }
            return $null
        }

        $codeSigning = @($certs | Where-Object { $_.HasPrivateKey -and (Test-HasCodeSigningEku -Cert $_) })
        if ($codeSigning.Count -eq 0) {
            return $null
        }

        $certumMatch = $codeSigning |
            Where-Object { $_.Issuer -match 'Certum' } |
            Sort-Object NotAfter -Descending |
            Select-Object -First 1
        if ($null -ne $certumMatch) {
            return ConvertTo-CertMetadata -Cert $certumMatch
        }

        $anyMatch = $codeSigning |
            Sort-Object NotAfter -Descending |
            Select-Object -First 1
        return ConvertTo-CertMetadata -Cert $anyMatch
    } finally {
        $store.Close()
        $store.Dispose()
    }
}

function Write-StoreDiagnostics {
    foreach ($location in @('CurrentUser', 'LocalMachine')) {
        Write-Host "--- $location\My certificates ---"
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', $location)
        try {
            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
            if ($store.Certificates.Count -eq 0) {
                Write-Host '  (empty)'
            } else {
                foreach ($c in $store.Certificates) {
                    Write-Host "  Thumbprint=$($c.Thumbprint) HasPrivateKey=$($c.HasPrivateKey) Subject=$($c.Subject)"
                }
            }
        } catch {
            Write-Host "  (unable to inspect $location\My: $($_.Exception.Message))"
        } finally {
            $store.Close()
            $store.Dispose()
        }
    }
}

function Find-SignTool {
    $kitRoots = @()
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $kitRoots += Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $kitRoots += Join-Path $env:ProgramFiles 'Windows Kits\10\bin'
    }

    $candidates = @()
    foreach ($root in $kitRoots) {
        if (Test-Path -LiteralPath $root -PathType Container) {
            $candidates += Get-ChildItem -Path $root -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -like '*\x64\signtool.exe' }
        }
    }

    if ($candidates.Count -gt 0) {
        $best = $candidates | Sort-Object -Descending -Property @{
            Expression = {
                $verDir = if ($_.Directory -and $_.Directory.Parent) { $_.Directory.Parent.Name } else { '' }
                $parsed = $null
                if ([version]::TryParse($verDir, [ref]$parsed)) { $parsed } else { [version]'0.0.0.0' }
            }
        }, FullName | Select-Object -First 1
        return $best.FullName
    }

    $cmd = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($null -ne $cmd) {
        return $cmd.Source
    }

    throw 'signtool.exe was not found under Windows Kits 10 or in PATH.'
}

if ($SelfTest) {
    Invoke-SelfTest
    exit 0
}

# 1. Validate inputs before touching SimplySign
if (-not $Path -or $Path.Count -eq 0) {
    throw 'At least one target file must be provided via -Path (or pass -SelfTest).'
}

$resolvedPaths = [System.Collections.Generic.List[string]]::new()
foreach ($item in $Path) {
    if ([string]::IsNullOrWhiteSpace($item)) {
        throw 'Empty file path provided in -Path.'
    }
    if (-not (Test-Path -LiteralPath $item -PathType Leaf)) {
        throw "Target file to sign does not exist: '$item'"
    }
    $resolvedPaths.Add((Resolve-Path -LiteralPath $item).Path)
}

if ([string]::IsNullOrWhiteSpace($Email)) {
    throw 'Certum email is missing. Set CERTUM_EMAIL (or CERTUM_USERNAME) or pass -Email.'
}
$Email = $Email.Trim()
if ($Email -match '\s') {
    throw 'Certum email must not contain whitespace.'
}

$otpConfig = Parse-OtpInput -RawInput $OtpInput

$normSha256 = if (-not [string]::IsNullOrWhiteSpace($CertSha256)) { ($CertSha256 -replace '[^0-9a-fA-F]', '').ToUpperInvariant() } else { '' }
$normSha1 = if (-not [string]::IsNullOrWhiteSpace($CertSha1)) { ($CertSha1 -replace '[^0-9a-fA-F]', '').ToUpperInvariant() } else { '' }

if (-not [string]::IsNullOrEmpty($normSha256) -and $normSha256.Length -ne 64) {
    throw "CERTUM_CERT_SHA256 must contain 64 hex characters (got $($normSha256.Length))."
}
if (-not [string]::IsNullOrEmpty($normSha1) -and $normSha1.Length -ne 40) {
    throw "CERTUM_CERT_SHA1 must contain 40 hex characters (got $($normSha1.Length))."
}

$workTempDir = Join-Path ([System.IO.Path]::GetTempPath()) 'certum-signing'
New-Item -ItemType Directory -Force -Path $workTempDir | Out-Null

# 2. Install Certum SimplySign Desktop if missing
if (-not (Test-Path -LiteralPath $SimplySignExePath -PathType Leaf)) {
    $msiPath = Join-Path $workTempDir "SimplySignDesktop-$SimplySignVersion-64-bit-en.msi"
    $msiLogPath = Join-Path $workTempDir "SimplySignDesktop-$SimplySignVersion-install.log"

    Write-Host "Downloading Certum SimplySign Desktop $SimplySignVersion..."
    Invoke-DownloadWithRetry -Uri $SimplySignMsiUrl -OutFile $msiPath

    $actualMsiHash = (Get-FileHash -LiteralPath $msiPath -Algorithm SHA256).Hash.ToUpperInvariant()
    if ($actualMsiHash -ne $SimplySignMsiSha256) {
        Remove-Item -LiteralPath $msiPath -Force -ErrorAction SilentlyContinue
        throw "SimplySign Desktop MSI SHA-256 mismatch. Expected $SimplySignMsiSha256, got $actualMsiHash."
    }
    Write-Host "Verified SimplySign Desktop MSI SHA-256: $actualMsiHash"

    Write-Host 'Installing Certum SimplySign Desktop silently...'
    $msiProc = Start-Process -FilePath 'msiexec.exe' -ArgumentList @(
        '/i', "`"$msiPath`"",
        '/quiet',
        '/norestart',
        '/l*v', "`"$msiLogPath`"",
        'ALLUSERS=1',
        'REBOOT=ReallySuppress'
    ) -Wait -PassThru

    if ($msiProc.ExitCode -notin @(0, 3010)) {
        if (Test-Path -LiteralPath $msiLogPath -PathType Leaf) {
            Write-Host '--- Tail 40 lines of SimplySign Desktop MSI install log ---'
            Get-Content -LiteralPath $msiLogPath -Tail 40 | ForEach-Object { Write-Host $_ }
        }
        throw "SimplySign Desktop MSI installation failed with exit code $($msiProc.ExitCode)."
    }

    if (-not (Test-Path -LiteralPath $SimplySignExePath -PathType Leaf)) {
        throw "SimplySign Desktop installer exited with $($msiProc.ExitCode), but '$SimplySignExePath' was not found."
    }
    Write-Host "Installed Certum SimplySign Desktop $SimplySignVersion (exit code $($msiProc.ExitCode))."
} else {
    Write-Host "Using existing SimplySign Desktop at '$SimplySignExePath'."
}

# 3. Pre-configure HKCU:\Software\Certum\SimplySign for unattended CI
$regPath = 'HKCU:\Software\Certum\SimplySign'
if (-not (Test-Path -Path $regPath)) {
    New-Item -Path $regPath -Force | Out-Null
}
$regSettings = [ordered]@{
    ShowLoginDialogOnStart             = 1
    ShowLoginDialogOnAppRequest        = 1
    RememberLastUserName               = 0
    Autostart                          = 0
    UnregisterCertificatesOnDisconnect = 0
    RememberPINinCSP                   = 1
    ForgetPINinCSPonDisconnect         = 1
    LangID                             = 9
}
foreach ($entry in $regSettings.GetEnumerator()) {
    New-ItemProperty -Path $regPath -Name $entry.Key -Value ([int]$entry.Value) -PropertyType DWord -Force | Out-Null
}
Write-Host "Configured unattended SimplySign registry keys under $regPath."

# 4. Download & import intermediate CA into CurrentUser\CA so CryptoAPI embeds full chain
$intermediatePath = Join-Path $workTempDir 'certum-intermediate.cer'
Write-Host "Downloading intermediate CA certificate from $IntermediateUrl..."
Invoke-DownloadWithRetry -Uri $IntermediateUrl -OutFile $intermediatePath

$caCert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($intermediatePath)
$caStore = [System.Security.Cryptography.X509Certificates.X509Store]::new('CA', 'CurrentUser')
try {
    $caStore.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $caStore.Add($caCert)
    Write-Host "Imported intermediate CA into CurrentUser\CA: $($caCert.Subject) (Thumbprint: $($caCert.Thumbprint))"
} finally {
    $caStore.Close()
    $caStore.Dispose()
    $caCert.Dispose()
}

# 5. Start SimplySign Desktop session, discover cert, sign & verify all targets
try {
    $existing = Get-Process -Name 'SimplySignDesktop' -ErrorAction SilentlyContinue
    if ($existing) {
        Write-Host 'Stopping existing SimplySignDesktop process...'
        $existing | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }

    $remaining = [CertumSigning.Totp]::SecondsRemaining($otpConfig.Period)
    if ($otpConfig.Period -ge 6 -and $remaining -lt 6) {
        $waitSeconds = $remaining + 1
        Write-Host "Waiting ${waitSeconds}s for fresh TOTP window..."
        Start-Sleep -Seconds $waitSeconds
    }

    $otp = [CertumSigning.Totp]::Now($otpConfig.Secret, $otpConfig.Digits, $otpConfig.Period, $otpConfig.Algorithm)
    Write-Host "Launching SimplySign Desktop (/autologin, TOTP=$($otpConfig.Algorithm)/$($otpConfig.Digits)/$($otpConfig.Period)s)..."
    $proc = Start-Process -FilePath $SimplySignExePath -ArgumentList '/autologin', $Email, $otp -PassThru

    $selectedCert = $null
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(90)
    while ($null -eq $selectedCert) {
        $selectedCert = Find-SigningCertificate -Sha256 $normSha256 -Sha1 $normSha1
        if ($null -ne $selectedCert) {
            break
        }
        if ($proc.HasExited) {
            Write-StoreDiagnostics
            throw "SimplySignDesktop.exe exited early (exit code $($proc.ExitCode)) before a matching signing certificate appeared in CurrentUser\My."
        }
        if ([DateTimeOffset]::UtcNow -ge $deadline) {
            Write-StoreDiagnostics
            throw 'Timed out after 90s waiting for Certum signing certificate to appear in CurrentUser\My.'
        }
        Start-Sleep -Seconds 3
    }

    Write-Host 'Discovered Certum signing certificate:'
    Write-Host "  Subject    : $($selectedCert.Subject)"
    Write-Host "  Issuer     : $($selectedCert.Issuer)"
    Write-Host "  Thumbprint : $($selectedCert.Thumbprint)"
    Write-Host "  SHA-256    : $($selectedCert.Sha256)"
    Write-Host "  NotAfter   : $($selectedCert.NotAfter.ToString('u'))"

    $signTool = Find-SignTool
    Write-Host "Using signtool.exe: $signTool"

    foreach ($file in $resolvedPaths) {
        $ext = [System.IO.Path]::GetExtension($file).ToLowerInvariant()
        $signArgs = [System.Collections.Generic.List[string]]::new()
        $signArgs.AddRange([string[]]@(
            'sign',
            '/sha1', $selectedCert.Thumbprint,
            '/fd', 'SHA256',
            '/tr', $TimestampServer,
            '/td', 'SHA256',
            '/v'
        ))
        if ($ext -in @('.exe', '.dll')) {
            if (-not [string]::IsNullOrWhiteSpace($Description)) {
                $signArgs.AddRange([string[]]@('/d', $Description))
            }
            if (-not [string]::IsNullOrWhiteSpace($DescriptionUrl)) {
                $signArgs.AddRange([string[]]@('/du', $DescriptionUrl))
            }
        }
        $signArgs.Add($file)
        $signArgArray = $signArgs.ToArray()

        $maxAttempts = 3
        $signed = $false
        $lastExit = 0
        for ($attempt = 1; $attempt -le $maxAttempts; $attempt++) {
            Write-Host "Signing '$file' (attempt $attempt/$maxAttempts)..."
            & $signTool @signArgArray
            $lastExit = $LASTEXITCODE
            if ($lastExit -eq 0) {
                $signed = $true
                break
            }
            Write-Warning "signtool failed for '$file' on attempt $attempt/$maxAttempts (exit code $lastExit)."
            if ($attempt -lt $maxAttempts) {
                Start-Sleep -Seconds 15
            }
        }

        if (-not $signed) {
            if ($ext -in @('.msix', '.msixbundle')) {
                Write-Host '--- Recent Microsoft-Windows-AppxPackaging/Operational events ---'
                $events = Get-WinEvent -LogName 'Microsoft-Windows-AppxPackaging/Operational' -MaxEvents 5 -ErrorAction SilentlyContinue
                foreach ($evt in $events) {
                    Write-Host "[$($evt.TimeCreated)] ID=$($evt.Id) Level=$($evt.LevelDisplayName): $($evt.Message)"
                }
            }
            throw "signtool failed to sign '$file' after $maxAttempts attempts (exit code $lastExit)."
        }

        Write-Host "Verifying signature on '$file'..."
        & $signTool verify /pa /v $file
        if ($LASTEXITCODE -ne 0) {
            throw "signtool verify /pa failed for '$file' with exit code $LASTEXITCODE."
        }
    }

    Write-Host "Successfully signed and verified $($resolvedPaths.Count) file(s)."
} finally {
    Stop-Process -Name 'SimplySignDesktop' -Force -ErrorAction SilentlyContinue
}
