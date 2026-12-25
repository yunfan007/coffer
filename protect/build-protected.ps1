#requires -Version 5.1
<#
.SYNOPSIS
构建 Coffer 程序保护版（密钥分段 + 程序集加密 + 内存加载）。

.DESCRIPTION
1. 以框架依赖方式发布 Coffer.dll；
2. 随机生成 5 段密钥片，拼合后 SHA-256 得到 32 字节密钥，用 AES-256-CBC 加密 Coffer.dll；
3. 密钥片逐字节混淆后写入 KeyShards.cs，密文写入 payload.bin，明文哈希写入 Integrity.cs；
4. 发布 protect\Coffer.Protected 为自包含单文件 exe，默认复制到 ..\发行版\Coffer-1.2.1-protected-win-x64.exe。

.EXAMPLE
pwsh -NoProfile -File protect\build-protected.ps1
#>
[CmdletBinding()]
param(
    [string]$Output
)

$ErrorActionPreference = 'Stop'
$protectDir = $PSScriptRoot
$root = Split-Path -Parent $protectDir
$loaderDir = Join-Path $protectDir 'Coffer.Protected'
if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $root '..\发行版\Coffer-1.2.1-protected-win-x64.exe'
}
$Output = [IO.Path]::GetFullPath($Output)
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('coffer-protect-' + [Guid]::NewGuid().ToString('N'))
$appOut = Join-Path $tempRoot 'app'
$pubOut = Join-Path $tempRoot 'pub'

function Invoke-Dotnet {
    param([string[]]$Arguments)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet 命令失败（退出码 $LASTEXITCODE）：dotnet $($Arguments -join ' ')"
    }
}

try {
    New-Item -ItemType Directory -Force -Path $appOut, $pubOut | Out-Null

    Write-Host '[1/4] 发布框架依赖版 Coffer.dll ...'
    Invoke-Dotnet @('publish', (Join-Path $root 'Coffer.csproj'), '-c', 'Release', '-p:SelfContained=false', '-p:PublishSingleFile=false', '-p:DebugType=none', '-o', $appOut)
    $dll = Join-Path $appOut 'Coffer.dll'
    if (-not (Test-Path -LiteralPath $dll)) {
        throw "未找到 $dll"
    }

    Write-Host '[2/4] 生成分段密钥并加密程序集 ...'
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    $shards = @()
    for ($i = 0; $i -lt 5; $i++) {
        $bytes = New-Object byte[] 32
        $rng.GetBytes($bytes)
        $shards += ,$bytes
    }
    $rng.Dispose()

    $concat = New-Object byte[] 160
    for ($i = 0; $i -lt 5; $i++) {
        [Buffer]::BlockCopy($shards[$i], 0, $concat, $i * 32, 32)
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    $key = $sha.ComputeHash($concat)
    $plain = [IO.File]::ReadAllBytes($dll)
    $hashBase64 = [Convert]::ToBase64String($sha.ComputeHash($plain))
    $sha.Dispose()

    $aes = [Security.Cryptography.Aes]::Create()
    $aes.KeySize = 256
    $aes.Mode = [Security.Cryptography.CipherMode]::CBC
    $aes.Padding = [Security.Cryptography.PaddingMode]::PKCS7
    $aes.Key = $key
    $iv = New-Object byte[] 16
    $rng2 = [Security.Cryptography.RandomNumberGenerator]::Create()
    $rng2.GetBytes($iv)
    $rng2.Dispose()
    $aes.IV = $iv
    $encryptor = $aes.CreateEncryptor()
    $cipher = $encryptor.TransformFinalBlock($plain, 0, $plain.Length)
    $encryptor.Dispose()
    $aes.Dispose()

    $payload = New-Object byte[] (16 + $cipher.Length)
    [Buffer]::BlockCopy($iv, 0, $payload, 0, 16)
    [Buffer]::BlockCopy($cipher, 0, $payload, 16, $cipher.Length)
    [IO.File]::WriteAllBytes((Join-Path $loaderDir 'payload.bin'), $payload)

    $sb = New-Object Text.StringBuilder
    [void]$sb.AppendLine('// 由 protect\build-protected.ps1 自动生成，请勿手工修改。')
    [void]$sb.AppendLine('using System.Security.Cryptography;')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('namespace Coffer.Protected;')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('internal static class KeyShards')
    [void]$sb.AppendLine('{')
    for ($i = 0; $i -lt 5; $i++) {
        $seed = (0x37 + $i * 11) -band 0xFF
        $step = (0x5B + $i * 6) -band 0xFF
        $masked = New-Object byte[] 32
        for ($j = 0; $j -lt 32; $j++) {
            $mask = (($seed + $j * $step) -band 0xFF)
            $masked[$j] = [byte]($shards[$i][$j] -bxor $mask)
        }
        $hex = ($masked | ForEach-Object { '0x{0:X2}' -f $_ }) -join ', '
        [void]$sb.AppendLine("    private static readonly byte[] S$i = { $hex };")
    }
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('    public static byte[] Combine()')
    [void]$sb.AppendLine('    {')
    for ($i = 0; $i -lt 5; $i++) {
        $seed = (0x37 + $i * 11) -band 0xFF
        $step = (0x5B + $i * 6) -band 0xFF
        [void]$sb.AppendLine("        byte[] p$i = Unmask(S$i, 0x$('{0:X2}' -f $seed), 0x$('{0:X2}' -f $step));")
    }
    [void]$sb.AppendLine('        byte[] buffer = new byte[160];')
    for ($i = 0; $i -lt 5; $i++) {
        [void]$sb.AppendLine("        Buffer.BlockCopy(p$i, 0, buffer, $($i * 32), 32);")
    }
    [void]$sb.AppendLine('        using var sha = SHA256.Create();')
    [void]$sb.AppendLine('        byte[] key = sha.ComputeHash(buffer);')
    [void]$sb.AppendLine('        Array.Clear(buffer, 0, buffer.Length);')
    [void]$sb.AppendLine('        Array.Clear(p0, 0, p0.Length); Array.Clear(p1, 0, p1.Length); Array.Clear(p2, 0, p2.Length);')
    [void]$sb.AppendLine('        Array.Clear(p3, 0, p3.Length); Array.Clear(p4, 0, p4.Length);')
    [void]$sb.AppendLine('        return key;')
    [void]$sb.AppendLine('    }')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('    private static byte[] Unmask(byte[] data, int seed, int step)')
    [void]$sb.AppendLine('    {')
    [void]$sb.AppendLine('        byte[] result = new byte[data.Length];')
    [void]$sb.AppendLine('        for (int i = 0; i < data.Length; i++)')
    [void]$sb.AppendLine('        {')
    [void]$sb.AppendLine('            result[i] = (byte)(data[i] ^ ((seed + i * step) & 0xFF));')
    [void]$sb.AppendLine('        }')
    [void]$sb.AppendLine('        return result;')
    [void]$sb.AppendLine('    }')
    [void]$sb.AppendLine('}')
    [IO.File]::WriteAllText((Join-Path $loaderDir 'KeyShards.cs'), $sb.ToString(), (New-Object Text.UTF8Encoding($false)))

    $integrity = @"
// 由 protect\build-protected.ps1 自动生成，请勿手工修改。
namespace Coffer.Protected;

internal static class Integrity
{
    public const string HashBase64 = "$hashBase64";
}
"@
    [IO.File]::WriteAllText((Join-Path $loaderDir 'Integrity.cs'), $integrity, (New-Object Text.UTF8Encoding($false)))

    Write-Host '[3/4] 发布保护版单文件 exe ...'
    Invoke-Dotnet @('publish', (Join-Path $loaderDir 'Coffer.Protected.csproj'), '-c', 'Release', '-r', 'win-x64', '-o', $pubOut)
    $built = Join-Path $pubOut 'Coffer.Protected.exe'
    if (-not (Test-Path -LiteralPath $built)) {
        throw "未生成 $built"
    }

    Write-Host '[4/4] 复制到发行版 ...'
    $outDir = Split-Path -Parent $Output
    if (-not (Test-Path -LiteralPath $outDir)) {
        New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    }
    Copy-Item -LiteralPath $built -Destination $Output -Force
    $size = (Get-Item -LiteralPath $Output).Length
    Write-Host ("保护版已生成：{0}（{1:N0} 字节）" -f $Output, $size)
}
finally {
    foreach ($generated in 'payload.bin', 'KeyShards.cs', 'Integrity.cs') {
        $path = Join-Path $loaderDir $generated
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
    }
    foreach ($dir in (Join-Path $loaderDir 'obj'), (Join-Path $loaderDir 'bin')) {
        if (Test-Path -LiteralPath $dir) {
            Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    if (Test-Path -LiteralPath $tempRoot) {
        Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}