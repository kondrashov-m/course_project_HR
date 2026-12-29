$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not (Test-Path -LiteralPath '.env')) {
        $generator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        try {
            $settings = foreach ($key in 'HR_DB_PASSWORD', 'HR_BROKER_PASSWORD', 'HR_DEMO_PASSWORD') {
                $buffer = New-Object byte[] 18
                $generator.GetBytes($buffer)
                $key + '=' + [BitConverter]::ToString($buffer).Replace('-', '')
            }
            Set-Content -LiteralPath '.env' -Value $settings -Encoding ascii
        } finally {
            $generator.Dispose()
        }
    }
    docker compose up -d --build
    if ($LASTEXITCODE -ne 0) { throw 'Docker Compose failed. Check Docker Desktop and the build log.' }
    foreach ($port in 5301..5304) {
        $deadline = (Get-Date).AddSeconds(60)
        do {
            try {
                $health = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 3
                if ($health.status -eq 'ok') { break }
            } catch {
                if ((Get-Date) -ge $deadline) {
                    throw "Service on port $port is unavailable. Check docker compose logs."
                }
            }
            Start-Sleep -Seconds 1
        } while ((Get-Date) -lt $deadline)
        if ($health.status -ne 'ok') { throw "Unexpected health status on port $port." }
        $health = $null
    }
    Write-Host 'Application: http://localhost:5301/'
    Write-Host 'Users: employee, manager, hr. Use HR_DEMO_PASSWORD from the local .env file.'
    Write-Host 'Grafana: http://localhost:3000/d/hr-leave'
} finally {
    Pop-Location
}
