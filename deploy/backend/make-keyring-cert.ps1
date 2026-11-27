<# Creates keyring.pfx (10-year self-signed certificate used only to encrypt the Data Protection key ring)
   and prints the values for .env / App Service settings. Keep a backup of the .pfx and password. #>
$ErrorActionPreference = 'Stop'
$pass = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(18)) -replace '[/+=]', ''
$rsa = [Security.Cryptography.RSA]::Create(3072)
$req = [Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Cafe Kiosk key ring', $rsa,
  [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
$cert = $req.CreateSelfSigned([DateTimeOffset]::UtcNow, [DateTimeOffset]::UtcNow.AddYears(10))
$bytes = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $pass)
[IO.File]::WriteAllBytes((Join-Path $PWD 'keyring.pfx'), $bytes)
"KEYRING_CERT_BASE64=$([Convert]::ToBase64String($bytes))"
"KEYRING_CERT_PASSWORD=$pass"
Write-Warning 'Store keyring.pfx and the password somewhere safe.'
