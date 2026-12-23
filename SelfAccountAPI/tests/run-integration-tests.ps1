#requires -Version 7.5
[CmdletBinding()]
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$script:TestsDir = $PSScriptRoot
$script:ProjectDir = Split-Path -Parent $PSScriptRoot
$script:ProjectFile = Join-Path $script:ProjectDir 'SelfAccountAPI.csproj'
$script:ApiDll = Join-Path $script:ProjectDir 'bin\Debug\net10.0\SelfAccountAPI.dll'
$script:LogPath = Join-Path $script:TestsDir 'test-output.log'
$script:TestToken = 'integration-test-token-not-a-secret'
$script:ChecksPassed = 0
$script:CurrentProcess = $null
$script:TempDir = $null
$script:CurrentLogPrefix = $null
$script:SavedEnvironment = @{}
$script:EnvironmentSaved = $false
$script:Http = $null
$script:BaseUrl = $null
$script:VaultId = $null
$script:ExitCode = 0
$script:EnvironmentNames = @(
    'SELFACCOUNT_API_DATA_DIR',
    'SELFACCOUNT_SYNC_TOKEN',
    'SELFACCOUNT_API_URLS',
    'ASPNETCORE_URLS',
    'ASPNETCORE_ENVIRONMENT',
    'DOTNET_ENVIRONMENT'
)

function Add-Pass {
    param([Parameter(Mandatory)][string]$Name)

    $script:ChecksPassed++
    Write-Host "PASS: $Name"
}

function Assert-True {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][bool]$Condition,
        [string]$Details = ''
    )

    if ($Condition) {
        Add-Pass -Name $Name
        return
    }

    if ($Details) {
        throw "FAIL: $Name ($Details)"
    }

    throw "FAIL: $Name"
}

function Assert-Equal {
    param(
        [Parameter(Mandatory)][string]$Name,
        [AllowNull()]$Expected,
        [AllowNull()]$Actual
    )

    $isEqual = $false
    if ($null -eq $Expected -or $null -eq $Actual) {
        $isEqual = ($null -eq $Expected) -and ($null -eq $Actual)
    }
    elseif ($Expected -is [string] -and $Actual -is [string]) {
        $isEqual = $Expected -ceq $Actual
    }
    elseif ($Expected -is [bool] -or $Actual -is [bool]) {
        $isEqual = ($Expected -is [bool]) -and ($Actual -is [bool]) -and ($Expected -eq $Actual)
    }
    else {
        $isEqual = $Expected -eq $Actual
    }

    $expectedType = if ($null -eq $Expected) { 'null' } else { $Expected.GetType().Name }
    $actualType = if ($null -eq $Actual) { 'null' } else { $Actual.GetType().Name }
    Assert-True -Name $Name -Condition $isEqual -Details "expected <$Expected> ($expectedType), got <$Actual> ($actualType)"
}

function Test-IsGuid {
    param([AllowNull()][object]$Value)

    if ($Value -isnot [string]) {
        return $false
    }

    $parsed = [Guid]::Empty
    return [Guid]::TryParse($Value, [ref]$parsed)
}

function Test-IsoUtcTimestamp {
    param([AllowNull()][object]$Value)

    return ($Value -is [string]) -and
        ($Value -cmatch '^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}\+00:00$')
}

function ConvertTo-ApiResponse {
    param([Parameter(Mandatory)][System.Net.Http.HttpResponseMessage]$Response)

    try {
        $text = $Response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $json = $null
        if (-not [string]::IsNullOrWhiteSpace($text)) {
            try {
                $json = $text | ConvertFrom-Json -AsHashtable -Depth 100 -DateKind String -ErrorAction Stop
            }
            catch {
                $json = $null
            }
        }

        $contentType = if ($null -eq $Response.Content.Headers.ContentType) {
            $null
        }
        else {
            $Response.Content.Headers.ContentType.ToString()
        }

        return [pscustomobject]@{
            StatusCode = [int]$Response.StatusCode
            Text       = $text
            Json       = $json
            ContentType = $contentType
        }
    }
    finally {
        $Response.Dispose()
    }
}

function Invoke-Api {
    param(
        [Parameter(Mandatory)]
        [ValidateSet('GET', 'POST')]
        [string]$Method,
        [Parameter(Mandatory)]
        [string]$Path,
        [AllowNull()]
        [string]$Body = $null,
        [AllowNull()]
        [string]$Token = $null,
        [switch]$NoAuth,
        [string]$ContentType = 'application/json'
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::new($Method),
        ($script:BaseUrl + $Path))

    try {
        if (-not $NoAuth) {
            $tokenToSend = if ($PSBoundParameters.ContainsKey('Token')) {
                if ($null -eq $Token) { '' } else { $Token }
            }
            else {
                $script:TestToken
            }
            [void]$request.Headers.TryAddWithoutValidation('X-Sync-Token', $tokenToSend)
        }

        if ($null -ne $Body) {
            $request.Content = [System.Net.Http.StringContent]::new(
                $Body,
                [System.Text.Encoding]::UTF8,
                $ContentType)
        }

        $response = $script:Http.SendAsync($request).GetAwaiter().GetResult()
        return ConvertTo-ApiResponse -Response $response
    }
    finally {
        $request.Dispose()
    }
}

function ConvertTo-RequestBody {
    param(
        [AllowEmptyString()]
        [string]$ClientId,
        [AllowEmptyCollection()]
        [object[]]$Mutations = @()
    )

    return ([ordered]@{
            clientId  = $ClientId
            mutations = @($Mutations)
        } | ConvertTo-Json -Depth 20 -Compress)
}

function Invoke-Sync {
    param(
        [Parameter(Mandatory)]
        [string]$ClientId,
        [AllowEmptyCollection()]
        [object[]]$Mutations = @(),
        [switch]$NoAuth,
        [AllowNull()]
        [string]$Token = $null
    )

    $body = ConvertTo-RequestBody -ClientId $ClientId -Mutations $Mutations
    $parameters = @{
        Method = 'POST'
        Path   = '/api/sync'
        Body   = $body
    }

    if ($NoAuth) {
        $parameters['NoAuth'] = $true
    }
    elseif ($PSBoundParameters.ContainsKey('Token')) {
        $parameters['Token'] = $Token
    }

    return Invoke-Api @parameters
}

function New-LiveMutation {
    param(
        [Parameter(Mandatory)]
        [string]$MutationId,
        [Parameter(Mandatory)]
        [string]$RecordId,
        [Parameter(Mandatory)]
        [long]$BaseVersion,
        [string]$Category = 'Work',
        [string]$Name = 'A1',
        [string]$Key = 'B2',
        [string]$Value = 'C3'
    )

    return [ordered]@{
        mutationId       = $MutationId
        recordId         = $RecordId
        baseVersion      = $BaseVersion
        deleted          = $false
        accountCategory  = $Category
        accountName      = $Name
        accountKey       = $Key
        accountValue     = $Value
    }
}

function New-DeleteMutation {
    param(
        [Parameter(Mandatory)]
        [string]$MutationId,
        [Parameter(Mandatory)]
        [string]$RecordId,
        [Parameter(Mandatory)]
        [long]$BaseVersion
    )

    return [ordered]@{
        mutationId  = $MutationId
        recordId    = $RecordId
        baseVersion = $BaseVersion
        deleted     = $true
    }
}

function Get-SingleResult {
    param(
        [Parameter(Mandatory)]
        $Response,
        [Parameter(Mandatory)]
        [string]$Context
    )

    $results = @($Response.Json['results'])
    Assert-Equal -Name "$Context returns exactly one result" -Expected 1 -Actual $results.Count
    return $results[0]
}

function New-ApiPostRequest {
    param(
        [Parameter(Mandatory)]
        [string]$Body,
        [Parameter(Mandatory)]
        [string]$Token
    )

    $request = [System.Net.Http.HttpRequestMessage]::new(
        [System.Net.Http.HttpMethod]::Post,
        "$($script:BaseUrl)/api/sync")
    [void]$request.Headers.TryAddWithoutValidation('X-Sync-Token', $Token)
    $request.Content = [System.Net.Http.StringContent]::new(
        $Body,
        [System.Text.Encoding]::UTF8,
        'application/json')
    return $request
}

function Get-ApiLogTail {
    param(
        [Parameter(Mandatory)]
        [string]$LogPrefix,
        [int]$TailLines = 30
    )

    $parts = @()
    foreach ($stream in @('stdout', 'stderr')) {
        $path = Join-Path $script:TempDir "${LogPrefix}.${stream}.log"
        if (Test-Path -LiteralPath $path) {
            $lines = @(Get-Content -LiteralPath $path -Tail $TailLines -ErrorAction SilentlyContinue)
            if ($lines.Count -gt 0) {
                $parts += "[$stream]`n$($lines -join "`n")"
            }
        }
    }

    return ($parts -join "`n")
}

function Start-TestApi {
    param([Parameter(Mandatory)][string]$LogPrefix)

    $script:CurrentLogPrefix = $LogPrefix
    $stdoutPath = Join-Path $script:TempDir "$LogPrefix.stdout.log"
    $stderrPath = Join-Path $script:TempDir "$LogPrefix.stderr.log"
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $quotedDll = '"' + $script:ApiDll + '"'

    $process = Start-Process -FilePath $dotnet `
        -ArgumentList $quotedDll `
        -WorkingDirectory $script:ProjectDir `
        -RedirectStandardOutput $stdoutPath `
        -RedirectStandardError $stderrPath `
        -PassThru `
        -WindowStyle Hidden
    $script:CurrentProcess = $process

    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline) {
        $process.Refresh()
        if ($process.HasExited) {
            throw "API process exited early with code $($process.ExitCode).`n$(Get-ApiLogTail -LogPrefix $LogPrefix)"
        }

        try {
            $health = Invoke-Api -Method GET -Path '/api/health' -NoAuth
            if ($health.StatusCode -eq 200) {
                return
            }
        }
        catch {
            # Kestrel may not be listening yet.
        }

        Start-Sleep -Milliseconds 150
    }

    throw "API was not healthy within 20 seconds.`n$(Get-ApiLogTail -LogPrefix $LogPrefix)"
}

function Stop-TestApi {
    $process = $script:CurrentProcess
    if ($null -eq $process) {
        return
    }

    $script:CurrentProcess = $null
    try {
        if (-not $process.HasExited) {
            try {
                $process.Kill($true)
            }
            catch {
                if (-not $process.HasExited) {
                    $process.Kill()
                }
            }

            if (-not $process.WaitForExit(10000)) {
                throw 'API process did not exit within 10 seconds after kill.'
            }
        }
    }
    finally {
        $process.Dispose()
    }
}

Start-Transcript -Path $script:LogPath -Force | Out-Null

try {
    if (-not $SkipBuild) {
        Write-Host '== Build =='
        & dotnet build $script:ProjectFile -v:minimal
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed with exit code $LASTEXITCODE."
        }
    }

    if (-not (Test-Path -LiteralPath $script:ApiDll -PathType Leaf)) {
        throw "API DLL not found: $($script:ApiDll)"
    }

    $script:TempDir = Join-Path ([System.IO.Path]::GetTempPath()) (
        'SelfAccountAPI-integration-' + [Guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $script:TempDir -ErrorAction Stop)

    $listener = [System.Net.Sockets.TcpListener]::new(
        [System.Net.IPAddress]::Loopback,
        0)
    $listener.Start()
    try {
        $port = ([System.Net.IPEndPoint]$listener.LocalEndpoint).Port
    }
    finally {
        $listener.Stop()
    }

    $script:BaseUrl = "http://127.0.0.1:$port"

    foreach ($name in $script:EnvironmentNames) {
        $script:SavedEnvironment[$name] =
            [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    $script:EnvironmentSaved = $true

    [Environment]::SetEnvironmentVariable('SELFACCOUNT_API_DATA_DIR', $script:TempDir, 'Process')
    [Environment]::SetEnvironmentVariable('SELFACCOUNT_SYNC_TOKEN', $script:TestToken, 'Process')
    [Environment]::SetEnvironmentVariable('SELFACCOUNT_API_URLS', $script:BaseUrl, 'Process')
    [Environment]::SetEnvironmentVariable('ASPNETCORE_URLS', $script:BaseUrl, 'Process')
    [Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', 'Production', 'Process')
    [Environment]::SetEnvironmentVariable('DOTNET_ENVIRONMENT', 'Production', 'Process')

    $handler = [System.Net.Http.SocketsHttpHandler]::new()
    $handler.UseProxy = $false
    $script:Http = [System.Net.Http.HttpClient]::new($handler)
    $script:Http.Timeout = [TimeSpan]::FromSeconds(30)

    Write-Host "== Starting API on $($script:BaseUrl) with isolated temp data =="
    Start-TestApi -LogPrefix 'api-run1'

    Assert-True -Name 'SQLite database is created in the selected temp data dir' `
        -Condition (Test-Path -LiteralPath (Join-Path $script:TempDir 'sync.db') -PathType Leaf)
    Assert-True -Name 'env-token mode does not create api-token.txt' `
        -Condition (-not (Test-Path -LiteralPath (Join-Path $script:TempDir 'api-token.txt')))

    # Health
    $health = Invoke-Api -Method GET -Path '/api/health' -NoAuth
    Assert-Equal -Name 'health returns 200 without authentication' -Expected 200 -Actual $health.StatusCode
    Assert-Equal -Name 'health JSON matches the protocol exactly' `
        -Expected '{"status":"ok","service":"SelfAccountAPI","protocolVersion":1}' `
        -Actual $health.Text
    Assert-True -Name 'health Content-Type is JSON' `
        -Condition ($health.ContentType -like 'application/json*') `
        -Details "got <$($health.ContentType)>"

    # Authentication
    $emptyBodyA = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @()
    $missingToken = Invoke-Api -Method POST -Path '/api/sync' -Body $emptyBodyA -NoAuth
    Assert-Equal -Name 'sync without token returns 401' -Expected 401 -Actual $missingToken.StatusCode
    Assert-Equal -Name 'missing-token body is exact unauthorized JSON' `
        -Expected '{"error":"unauthorized"}' -Actual $missingToken.Text

    $badToken = Invoke-Api -Method POST -Path '/api/sync' -Body $emptyBodyA -Token 'wrong-integration-token'
    Assert-Equal -Name 'sync with a bad token returns 401' -Expected 401 -Actual $badToken.StatusCode
    Assert-Equal -Name 'bad-token body is exact unauthorized JSON' `
        -Expected '{"error":"unauthorized"}' -Actual $badToken.Text

    # Malformed JSON
    $malformed = Invoke-Api -Method POST -Path '/api/sync' `
        -Body '{"clientId":"client-a","mutations":[' -Token $script:TestToken
    Assert-Equal -Name 'malformed JSON returns 400' -Expected 400 -Actual $malformed.StatusCode
    Assert-True -Name 'malformed JSON returns a JSON error object' `
        -Condition (
            $null -ne $malformed.Json -and
            $malformed.Json.ContainsKey('error') -and
            $malformed.Json['error'] -is [string] -and
            $malformed.Json['error'].Length -gt 0
        )

    # Empty pull creates/returns vaultId
    $pullA = Invoke-Sync -ClientId 'client-a' -Mutations @()
    Assert-Equal -Name 'empty pull returns 200' -Expected 200 -Actual $pullA.StatusCode
    Assert-True -Name 'empty pull response has exactly the four contract fields' `
        -Condition (
            $null -ne $pullA.Json -and
            ((@($pullA.Json.Keys) | Sort-Object) -join ',') -ceq 'records,results,serverTimeUtc,vaultId'
        ) `
        -Details "keys: $((@($pullA.Json.Keys) | Sort-Object) -join ',')"
    Assert-True -Name 'empty pull has a GUID vaultId' -Condition (Test-IsGuid $pullA.Json['vaultId'])
    Assert-True -Name 'empty pull serverTimeUtc has ISO UTC format' `
        -Condition (Test-IsoUtcTimestamp $pullA.Json['serverTimeUtc'])
    Assert-Equal -Name 'empty pull returns zero results' -Expected 0 -Actual @($pullA.Json['results']).Count
    Assert-Equal -Name 'empty pull returns zero records' -Expected 0 -Actual @($pullA.Json['records']).Count
    $script:VaultId = [string]$pullA.Json['vaultId']

    # Create accepted at v1
    $recordId = [Guid]::NewGuid().ToString('D')
    $createMutationId = [Guid]::NewGuid().ToString('D')
    $createMutation = New-LiveMutation -MutationId $createMutationId -RecordId $recordId `
        -BaseVersion 0 -Category 'Work' -Name 'AA11' -Key 'BB22' -Value 'CC33'
    $createBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @($createMutation)
    $create = Invoke-Api -Method POST -Path '/api/sync' -Body $createBody

    Assert-Equal -Name 'create returns 200' -Expected 200 -Actual $create.StatusCode
    Assert-Equal -Name 'create preserves vaultId' -Expected $script:VaultId -Actual $create.Json['vaultId']
    Assert-True -Name 'create serverTimeUtc has ISO UTC format' `
        -Condition (Test-IsoUtcTimestamp $create.Json['serverTimeUtc'])
    $createResult = Get-SingleResult -Response $create -Context 'create'
    Assert-Equal -Name 'create result mutationId echoes input' -Expected $createMutationId -Actual $createResult['mutationId']
    Assert-Equal -Name 'create result recordId echoes input' -Expected $recordId -Actual $createResult['recordId']
    Assert-Equal -Name 'create result status is accepted' -Expected 'accepted' -Actual $createResult['status']
    Assert-True -Name 'create result message is null' `
        -Condition ($createResult.ContainsKey('message') -and $null -eq $createResult['message'])

    $recordV1 = $createResult['record']
    Assert-True -Name 'create result contains a record object' `
        -Condition ($recordV1 -is [System.Collections.IDictionary])
    Assert-Equal -Name 'create record version is 1' -Expected 1 -Actual $recordV1['version']
    Assert-True -Name 'create record is not deleted' `
        -Condition ($recordV1['deleted'] -is [bool] -and -not $recordV1['deleted'])
    Assert-Equal -Name 'create record accountCategory is stored' -Expected 'Work' -Actual $recordV1['accountCategory']
    Assert-Equal -Name 'create record accountName is stored' -Expected 'AA11' -Actual $recordV1['accountName']
    Assert-Equal -Name 'create record accountKey is stored' -Expected 'BB22' -Actual $recordV1['accountKey']
    Assert-Equal -Name 'create record accountValue is stored' -Expected 'CC33' -Actual $recordV1['accountValue']
    Assert-Equal -Name 'create record updatedByClientId is client-a' -Expected 'client-a' -Actual $recordV1['updatedByClientId']
    Assert-True -Name 'create record updatedAtUtc has ISO UTC format' `
        -Condition (Test-IsoUtcTimestamp $recordV1['updatedAtUtc'])
    Assert-Equal -Name 'create record updatedAtUtc equals serverTimeUtc' `
        -Expected $create.Json['serverTimeUtc'] -Actual $recordV1['updatedAtUtc']

    $createRecords = @($create.Json['records'])
    Assert-Equal -Name 'create response returns one record' -Expected 1 -Actual $createRecords.Count
    Assert-Equal -Name 'create response record id is the created id' -Expected $recordId -Actual $createRecords[0]['recordId']
    Assert-Equal -Name 'create response record version is 1' -Expected 1 -Actual $createRecords[0]['version']
    $createTime = [string]$recordV1['updatedAtUtc']

    # Idempotent retry of the create
    $createRetry = Invoke-Api -Method POST -Path '/api/sync' -Body $createBody
    Assert-Equal -Name 'idempotent create retry returns 200' -Expected 200 -Actual $createRetry.StatusCode
    $createRetryResult = Get-SingleResult -Response $createRetry -Context 'idempotent create retry'
    Assert-Equal -Name 'idempotent create retry status is accepted' -Expected 'accepted' -Actual $createRetryResult['status']
    Assert-Equal -Name 'idempotent create retry stays at version 1' -Expected 1 -Actual $createRetryResult['record']['version']
    Assert-Equal -Name 'idempotent create retry preserves updatedAtUtc' `
        -Expected $createTime -Actual $createRetryResult['record']['updatedAtUtc']
    Assert-Equal -Name 'idempotent create retry preserves accountName' `
        -Expected 'AA11' -Actual $createRetryResult['record']['accountName']
    Assert-Equal -Name 'idempotent create retry returns one record at v1' `
        -Expected 1 -Actual @($createRetry.Json['records'])[0]['version']

    # Second client pull
    $pullB = Invoke-Sync -ClientId 'client-b' -Mutations @()
    Assert-Equal -Name 'second client pull returns 200' -Expected 200 -Actual $pullB.StatusCode
    Assert-Equal -Name 'second client pull keeps the same vaultId' `
        -Expected $script:VaultId -Actual $pullB.Json['vaultId']
    Assert-Equal -Name 'second client pull has no results' -Expected 0 -Actual @($pullB.Json['results']).Count
    $recordsPullB = @($pullB.Json['records'])
    Assert-Equal -Name 'second client pull sees one record' -Expected 1 -Actual $recordsPullB.Count
    Assert-Equal -Name 'second client pull sees the created recordId' -Expected $recordId -Actual $recordsPullB[0]['recordId']
    Assert-Equal -Name 'second client pull sees version 1' -Expected 1 -Actual $recordsPullB[0]['version']
    Assert-Equal -Name 'second client pull sees the original accountName' `
        -Expected 'AA11' -Actual $recordsPullB[0]['accountName']

    # Stale update from client-b (baseVersion 0 vs current 1) conflicts
    $stale1Id = [Guid]::NewGuid().ToString('D')
    $stale1Mutation = New-LiveMutation -MutationId $stale1Id -RecordId $recordId `
        -BaseVersion 0 -Category 'Stale Category' -Name 'DEAD' -Key 'BEEF' -Value 'CAFE'
    $stale1Response = Invoke-Sync -ClientId 'client-b' -Mutations @($stale1Mutation)
    Assert-Equal -Name 'stale update returns HTTP 200' -Expected 200 -Actual $stale1Response.StatusCode
    $stale1Result = Get-SingleResult -Response $stale1Response -Context 'stale update'
    Assert-Equal -Name 'stale update result status is conflict' -Expected 'conflict' -Actual $stale1Result['status']
    Assert-Equal -Name 'stale update echoes mutationId' -Expected $stale1Id -Actual $stale1Result['mutationId']
    Assert-Equal -Name 'stale update echoes recordId' -Expected $recordId -Actual $stale1Result['recordId']
    Assert-True -Name 'conflict message is null' `
        -Condition ($stale1Result.ContainsKey('message') -and $null -eq $stale1Result['message'])
    Assert-Equal -Name 'stale update conflict returns current version 1' `
        -Expected 1 -Actual $stale1Result['record']['version']
    Assert-Equal -Name 'stale update conflict returns current accountName' `
        -Expected 'AA11' -Actual $stale1Result['record']['accountName']
    Assert-Equal -Name 'stale update does not change updatedAtUtc' `
        -Expected $createTime -Actual $stale1Result['record']['updatedAtUtc']
    Assert-Equal -Name 'stale update does not change updatedByClientId' `
        -Expected 'client-a' -Actual $stale1Result['record']['updatedByClientId']
    Assert-Equal -Name 'stale update response still lists one unchanged record' `
        -Expected 1 -Actual @($stale1Response.Json['records'])[0]['version']

    # Accepted update to v2
    $updateId = [Guid]::NewGuid().ToString('D')
    $update2Mutation = New-LiveMutation -MutationId $updateId -RecordId $recordId `
        -BaseVersion 1 -Category 'Work Updated' -Name '1122' -Key '3344' -Value '5566'
    $update2Response = Invoke-Sync -ClientId 'client-b' -Mutations @($update2Mutation)
    Assert-Equal -Name 'valid update returns HTTP 200' -Expected 200 -Actual $update2Response.StatusCode
    $update2Result = Get-SingleResult -Response $update2Response -Context 'update to v2'
    Assert-Equal -Name 'valid update status is accepted' -Expected 'accepted' -Actual $update2Result['status']
    $recordV2 = $update2Result['record']
    Assert-Equal -Name 'valid update increments version to 2' -Expected 2 -Actual $recordV2['version']
    Assert-True -Name 'valid update record is alive' `
        -Condition ($recordV2['deleted'] -is [bool] -and -not $recordV2['deleted'])
    Assert-Equal -Name 'valid update stores new accountCategory' -Expected 'Work Updated' -Actual $recordV2['accountCategory']
    Assert-Equal -Name 'valid update stores new accountName' -Expected '1122' -Actual $recordV2['accountName']
    Assert-Equal -Name 'valid update stores new accountKey' -Expected '3344' -Actual $recordV2['accountKey']
    Assert-Equal -Name 'valid update stores new accountValue' -Expected '5566' -Actual $recordV2['accountValue']
    Assert-Equal -Name 'valid update records client-b as updater' -Expected 'client-b' -Actual $recordV2['updatedByClientId']
    Assert-Equal -Name 'valid update record updatedAtUtc equals serverTimeUtc' `
        -Expected $update2Response.Json['serverTimeUtc'] -Actual $recordV2['updatedAtUtc']
    $v2Time = [string]$recordV2['updatedAtUtc']

    # Another stale update (baseVersion 1 vs current 2) conflicts
    $stale2Id = [Guid]::NewGuid().ToString('D')
    $stale2Mutation = New-LiveMutation -MutationId $stale2Id -RecordId $recordId `
        -BaseVersion 1 -Category 'Stale Again' -Name '9999' -Key '8888' -Value '7777'
    $stale2Response = Invoke-Sync -ClientId 'client-a' -Mutations @($stale2Mutation)
    Assert-Equal -Name 'second stale update returns HTTP 200' -Expected 200 -Actual $stale2Response.StatusCode
    $stale2Result = Get-SingleResult -Response $stale2Response -Context 'second stale update'
    Assert-Equal -Name 'second stale update status is conflict' -Expected 'conflict' -Actual $stale2Result['status']
    Assert-Equal -Name 'second stale update returns current version 2' `
        -Expected 2 -Actual $stale2Result['record']['version']
    Assert-Equal -Name 'second stale update returns current accountCategory' `
        -Expected 'Work Updated' -Actual $stale2Result['record']['accountCategory']
    Assert-Equal -Name 'second stale update returns current accountName' `
        -Expected '1122' -Actual $stale2Result['record']['accountName']
    Assert-Equal -Name 'second stale update preserves v2 updatedAtUtc' `
        -Expected $v2Time -Actual $stale2Result['record']['updatedAtUtc']
    Assert-Equal -Name 'second stale update response still lists v2' `
        -Expected 2 -Actual @($stale2Response.Json['records'])[0]['version']

    # Accepted delete to v3 tombstone
    $deleteId = [Guid]::NewGuid().ToString('D')
    $deleteMutation = New-DeleteMutation -MutationId $deleteId -RecordId $recordId -BaseVersion 2
    $deleteBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @($deleteMutation)
    $deleteResponse = Invoke-Api -Method POST -Path '/api/sync' -Body $deleteBody
    Assert-Equal -Name 'valid delete returns HTTP 200' -Expected 200 -Actual $deleteResponse.StatusCode
    $deleteResult = Get-SingleResult -Response $deleteResponse -Context 'delete to v3'
    Assert-Equal -Name 'valid delete status is accepted' -Expected 'accepted' -Actual $deleteResult['status']
    Assert-Equal -Name 'valid delete echoes mutationId' -Expected $deleteId -Actual $deleteResult['mutationId']
    $tombstone = $deleteResult['record']
    Assert-Equal -Name 'valid delete increments version to 3' -Expected 3 -Actual $tombstone['version']
    Assert-True -Name 'valid delete sets deleted=true' `
        -Condition ($tombstone['deleted'] -is [bool] -and $tombstone['deleted'])
    foreach ($field in @('accountCategory', 'accountName', 'accountKey', 'accountValue')) {
        Assert-True -Name "delete tombstone clears $field to an empty string" `
            -Condition ($tombstone[$field] -is [string] -and $tombstone[$field].Length -eq 0) `
            -Details "got <$($tombstone[$field])>"
    }
    Assert-Equal -Name 'delete tombstone records client-a as updater' `
        -Expected 'client-a' -Actual $tombstone['updatedByClientId']
    Assert-True -Name 'delete tombstone updatedAtUtc has ISO UTC format' `
        -Condition (Test-IsoUtcTimestamp $tombstone['updatedAtUtc'])
    Assert-Equal -Name 'delete tombstone updatedAtUtc equals serverTimeUtc' `
        -Expected $deleteResponse.Json['serverTimeUtc'] -Actual $tombstone['updatedAtUtc']
    $tombstoneTime = [string]$tombstone['updatedAtUtc']

    $deleteRecords = @($deleteResponse.Json['records'])
    Assert-Equal -Name 'delete response still returns the tombstone' -Expected 1 -Actual $deleteRecords.Count
    Assert-Equal -Name 'delete response record is v3 tombstone' -Expected 3 -Actual $deleteRecords[0]['version']
    Assert-True -Name 'delete response record is marked deleted' `
        -Condition ($deleteRecords[0]['deleted'] -is [bool] -and $deleteRecords[0]['deleted'])

    # Idempotent delete retry has omitted account fields and must not bump version
    $deleteRetry = Invoke-Api -Method POST -Path '/api/sync' -Body $deleteBody
    Assert-Equal -Name 'idempotent delete retry returns 200' -Expected 200 -Actual $deleteRetry.StatusCode
    $deleteRetryResult = Get-SingleResult -Response $deleteRetry -Context 'idempotent delete retry'
    Assert-Equal -Name 'idempotent delete retry status is accepted' `
        -Expected 'accepted' -Actual $deleteRetryResult['status']
    Assert-Equal -Name 'idempotent delete retry stays at version 3' `
        -Expected 3 -Actual $deleteRetryResult['record']['version']
    Assert-Equal -Name 'idempotent delete retry preserves tombstone updatedAtUtc' `
        -Expected $tombstoneTime -Actual $deleteRetryResult['record']['updatedAtUtc']
    Assert-True -Name 'idempotent delete retry returns a deleted tombstone' `
        -Condition ($deleteRetryResult['record']['deleted'] -is [bool] -and $deleteRetryResult['record']['deleted'])

    # Updates/deletes that target nonexistent records, and a stale delete
    $missingId = [Guid]::NewGuid().ToString('D')
    $missingUpdateId = [Guid]::NewGuid().ToString('D')
    $missingUpdate = New-LiveMutation -MutationId $missingUpdateId -RecordId $missingId `
        -BaseVersion 1 -Category 'Missing' -Name 'M1' -Key 'M2' -Value 'M3'
    $missingUpdateResponse = Invoke-Sync -ClientId 'client-a' -Mutations @($missingUpdate)
    $missingUpdateResult = Get-SingleResult -Response $missingUpdateResponse -Context 'update missing record'
    Assert-Equal -Name 'update missing record returns HTTP 200' `
        -Expected 200 -Actual $missingUpdateResponse.StatusCode
    Assert-Equal -Name 'update missing record is a conflict' `
        -Expected 'conflict' -Actual $missingUpdateResult['status']
    Assert-True -Name 'update missing record returns record=null' `
        -Condition ($null -eq $missingUpdateResult['record'])
    Assert-True -Name 'update missing record conflict message is null' `
        -Condition ($missingUpdateResult.ContainsKey('message') -and $null -eq $missingUpdateResult['message'])

    $missingDeleteId = [Guid]::NewGuid().ToString('D')
    $missingDelete = New-DeleteMutation -MutationId $missingDeleteId -RecordId $missingId -BaseVersion 1
    $missingDeleteResponse = Invoke-Sync -ClientId 'client-a' -Mutations @($missingDelete)
    $missingDeleteResult = Get-SingleResult -Response $missingDeleteResponse -Context 'delete missing record'
    Assert-Equal -Name 'delete missing record returns HTTP 200' `
        -Expected 200 -Actual $missingDeleteResponse.StatusCode
    Assert-Equal -Name 'delete missing record is a conflict' `
        -Expected 'conflict' -Actual $missingDeleteResult['status']
    Assert-True -Name 'delete missing record returns record=null' `
        -Condition ($null -eq $missingDeleteResult['record'])
    Assert-Equal -Name 'missing-record conflicts do not create extra records' `
        -Expected 1 -Actual @($missingDeleteResponse.Json['records']).Count

    $staleDeleteId = [Guid]::NewGuid().ToString('D')
    $staleDelete = New-DeleteMutation -MutationId $staleDeleteId -RecordId $recordId -BaseVersion 2
    $staleDeleteResponse = Invoke-Sync -ClientId 'client-a' -Mutations @($staleDelete)
    $staleDeleteResult = Get-SingleResult -Response $staleDeleteResponse -Context 'stale delete'
    Assert-Equal -Name 'stale delete is a conflict' -Expected 'conflict' -Actual $staleDeleteResult['status']
    Assert-Equal -Name 'stale delete returns current tombstone v3' `
        -Expected 3 -Actual $staleDeleteResult['record']['version']
    Assert-True -Name 'stale delete returns current tombstone deleted=true' `
        -Condition ($staleDeleteResult['record']['deleted'] -is [bool] -and $staleDeleteResult['record']['deleted'])
    Assert-Equal -Name 'stale delete does not change tombstone updatedAtUtc' `
        -Expected $tombstoneTime -Actual $staleDeleteResult['record']['updatedAtUtc']

    # Additional per-item and whole-request validation checks
    $emptyNameMutation = New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) `
        -RecordId $missingId -BaseVersion 0 -Category 'Work' -Name '' -Key 'FF' -Value 'EE'
    $emptyNameResponse = Invoke-Sync -ClientId 'client-a' -Mutations @($emptyNameMutation)
    Assert-Equal -Name 'invalid item still uses HTTP 200' -Expected 200 -Actual $emptyNameResponse.StatusCode
    $emptyNameResult = Get-SingleResult -Response $emptyNameResponse -Context 'invalid empty accountName'
    Assert-Equal -Name 'empty accountName is rejected' -Expected 'rejected' -Actual $emptyNameResult['status']
    Assert-True -Name 'rejected result has a non-empty message' `
        -Condition ($emptyNameResult['message'] -is [string] -and $emptyNameResult['message'].Length -gt 0)
    Assert-True -Name 'rejected result returns record=null for nonexistent record' `
        -Condition ($null -eq $emptyNameResult['record'])

    $negativeVersionMutation = New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) `
        -RecordId $missingId -BaseVersion -1 -Category 'Work' -Name 'AA' -Key 'BB' -Value 'CC'
    $negativeVersionResponse = Invoke-Sync -ClientId 'client-a' -Mutations @($negativeVersionMutation)
    $negativeVersionResult = Get-SingleResult -Response $negativeVersionResponse -Context 'negative baseVersion'
    Assert-Equal -Name 'negative baseVersion is rejected' `
        -Expected 'rejected' -Actual $negativeVersionResult['status']

    $duplicateRecordId = [Guid]::NewGuid().ToString('D')
    $duplicateRecordBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @(
        (New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) -RecordId $duplicateRecordId -BaseVersion 0),
        (New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) -RecordId $duplicateRecordId -BaseVersion 0)
    )
    $duplicateRecordResponse = Invoke-Api -Method POST -Path '/api/sync' -Body $duplicateRecordBody
    Assert-Equal -Name 'duplicate recordId within a request returns 400' `
        -Expected 400 -Actual $duplicateRecordResponse.StatusCode
    Assert-True -Name 'duplicate recordId returns JSON error' `
        -Condition ($duplicateRecordResponse.Json.ContainsKey('error'))

    $duplicateMutationId = [Guid]::NewGuid().ToString('D')
    $duplicateMutationBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @(
        (New-LiveMutation -MutationId $duplicateMutationId -RecordId ([Guid]::NewGuid().ToString('D')) -BaseVersion 0),
        (New-LiveMutation -MutationId $duplicateMutationId -RecordId ([Guid]::NewGuid().ToString('D')) -BaseVersion 0)
    )
    $duplicateMutationResponse = Invoke-Api -Method POST -Path '/api/sync' -Body $duplicateMutationBody
    Assert-Equal -Name 'duplicate mutationId within a request returns 400' `
        -Expected 400 -Actual $duplicateMutationResponse.StatusCode

    $tooManyMutations = @()
    for ($i = 0; $i -lt 501; $i++) {
        $tooManyMutations += New-LiveMutation `
            -MutationId ([Guid]::NewGuid().ToString('D')) `
            -RecordId ([Guid]::NewGuid().ToString('D')) `
            -BaseVersion 0
    }
    $tooManyBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations $tooManyMutations
    $tooManyResponse = Invoke-Api -Method POST -Path '/api/sync' -Body $tooManyBody
    Assert-Equal -Name 'more than 500 mutations returns 400' `
        -Expected 400 -Actual $tooManyResponse.StatusCode

    $emptyClientBody = ConvertTo-RequestBody -ClientId '' -Mutations @()
    $emptyClientResponse = Invoke-Api -Method POST -Path '/api/sync' -Body $emptyClientBody
    Assert-Equal -Name 'empty clientId returns 400' -Expected 400 -Actual $emptyClientResponse.StatusCode

    $wrongContentTypeResponse = Invoke-Api -Method POST -Path '/api/sync' `
        -Body $emptyBodyA -Token $script:TestToken -ContentType 'text/plain'
    Assert-Equal -Name 'non-JSON Content-Type returns 400' `
        -Expected 400 -Actual $wrongContentTypeResponse.StatusCode

    $validationPull = Invoke-Sync -ClientId 'client-a' -Mutations @()
    Assert-Equal -Name 'invalid requests do not change stored version' `
        -Expected 3 -Actual @($validationPull.Json['records'])[0]['version']
    Assert-True -Name 'invalid requests do not create a record for the missing id' `
        -Condition (@($validationPull.Json['records'] | Where-Object { $_['recordId'] -ceq $missingId }).Count -eq 0)

    # Persistence across a hard process stop/start using the same temp data dir
    Write-Host '== Restarting API for persistence check =='
    $beforeRestartPull = Invoke-Sync -ClientId 'client-a' -Mutations @()
    $beforeRestartRecordJson = ConvertTo-Json -InputObject @($beforeRestartPull.Json['records']) -Depth 20 -Compress

    Stop-TestApi
    Start-TestApi -LogPrefix 'api-run2'

    $afterRestartPull = Invoke-Sync -ClientId 'client-a' -Mutations @()
    Assert-Equal -Name 'restart returns HTTP 200' -Expected 200 -Actual $afterRestartPull.StatusCode
    Assert-Equal -Name 'restart keeps the same vaultId' `
        -Expected $script:VaultId -Actual $afterRestartPull.Json['vaultId']
    Assert-Equal -Name 'restart pull has zero results' `
        -Expected 0 -Actual @($afterRestartPull.Json['results']).Count
    $afterRestartRecords = @($afterRestartPull.Json['records'])
    Assert-Equal -Name 'restart keeps exactly the persisted tombstone' `
        -Expected 1 -Actual $afterRestartRecords.Count
    $afterRestartRecordJson = ConvertTo-Json -InputObject $afterRestartRecords -Depth 20 -Compress
    Assert-Equal -Name 'restart preserves the full v3 tombstone record' `
        -Expected $beforeRestartRecordJson -Actual $afterRestartRecordJson

    # Concurrent conflicting updates must serialize: one accepted, one conflict
    $record2Id = [Guid]::NewGuid().ToString('D')
    $create2Mutation = New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) `
        -RecordId $record2Id -BaseVersion 0 -Category 'Concurrent' -Name 'C1' -Key 'C2' -Value 'C3'
    $create2Response = Invoke-Sync -ClientId 'client-a' -Mutations @($create2Mutation)
    $create2Result = Get-SingleResult -Response $create2Response -Context 'create second record'
    Assert-Equal -Name 'second record starts at version 1' `
        -Expected 1 -Actual $create2Result['record']['version']

    $concurrentMutationA = New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) `
        -RecordId $record2Id -BaseVersion 1 -Category 'Concurrent A' -Name 'AAAA' -Key 'BBBB' -Value 'CCCC'
    $concurrentMutationB = New-LiveMutation -MutationId ([Guid]::NewGuid().ToString('D')) `
        -RecordId $record2Id -BaseVersion 1 -Category 'Concurrent B' -Name 'DDDD' -Key 'EEEE' -Value 'FFFF'
    $concurrentBodyA = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @($concurrentMutationA)
    $concurrentBodyB = ConvertTo-RequestBody -ClientId 'client-b' -Mutations @($concurrentMutationB)
    $requestA = New-ApiPostRequest -Body $concurrentBodyA -Token $script:TestToken
    $requestB = New-ApiPostRequest -Body $concurrentBodyB -Token $script:TestToken
    try {
        $taskA = $script:Http.SendAsync($requestA)
        $taskB = $script:Http.SendAsync($requestB)
        $messageA = $taskA.GetAwaiter().GetResult()
        $messageB = $taskB.GetAwaiter().GetResult()
        $concurrentResponseA = ConvertTo-ApiResponse -Response $messageA
        $concurrentResponseB = ConvertTo-ApiResponse -Response $messageB
    }
    finally {
        $requestA.Dispose()
        $requestB.Dispose()
    }

    Assert-Equal -Name 'first concurrent update returns HTTP 200' `
        -Expected 200 -Actual $concurrentResponseA.StatusCode
    Assert-Equal -Name 'second concurrent update returns HTTP 200' `
        -Expected 200 -Actual $concurrentResponseB.StatusCode
    $concurrentResultA = Get-SingleResult -Response $concurrentResponseA -Context 'concurrent update A'
    $concurrentResultB = Get-SingleResult -Response $concurrentResponseB -Context 'concurrent update B'
    $concurrentStatuses = (@($concurrentResultA['status'], $concurrentResultB['status']) | Sort-Object) -join ','
    Assert-Equal -Name 'concurrent updates serialize to one accepted and one conflict' `
        -Expected 'accepted,conflict' -Actual $concurrentStatuses

    if ($concurrentResultA['status'] -ceq 'accepted') {
        $acceptedConcurrentResult = $concurrentResultA
        $conflictConcurrentResult = $concurrentResultB
    }
    else {
        $acceptedConcurrentResult = $concurrentResultB
        $conflictConcurrentResult = $concurrentResultA
    }
    Assert-Equal -Name 'concurrent accepted update reaches version 2' `
        -Expected 2 -Actual $acceptedConcurrentResult['record']['version']
    Assert-Equal -Name 'concurrent conflict returns the accepted v2 record' `
        -Expected $acceptedConcurrentResult['record']['version'] `
        -Actual $conflictConcurrentResult['record']['version']
    Assert-Equal -Name 'concurrent conflict returns the accepted v2 fields' `
        -Expected $acceptedConcurrentResult['record']['accountName'] `
        -Actual $conflictConcurrentResult['record']['accountName']
    Assert-Equal -Name 'concurrent conflict returns the accepted v2 updater' `
        -Expected $acceptedConcurrentResult['record']['updatedByClientId'] `
        -Actual $conflictConcurrentResult['record']['updatedByClientId']
    Assert-True -Name 'concurrent conflict message is null' `
        -Condition ($conflictConcurrentResult.ContainsKey('message') -and $null -eq $conflictConcurrentResult['message'])

    $afterConcurrentPull = Invoke-Sync -ClientId 'client-a' -Mutations @()
    $recordsAfterConcurrent = @($afterConcurrentPull.Json['records'])
    Assert-Equal -Name 'after concurrency the server returns two records' `
        -Expected 2 -Actual $recordsAfterConcurrent.Count
    $returnedIds = @($recordsAfterConcurrent | ForEach-Object { $_['recordId'] })
    Assert-Equal -Name 'records are ordered by recordId' `
        -Expected ((@($returnedIds) | Sort-Object) -join ',') -Actual ($returnedIds -join ',')
    $record2AfterConcurrent = @($recordsAfterConcurrent | Where-Object { $_['recordId'] -ceq $record2Id })
    Assert-Equal -Name 'concurrent updates persist one final record2' `
        -Expected 1 -Actual $record2AfterConcurrent.Count
    Assert-Equal -Name 'concurrent final record2 matches the accepted result' `
        -Expected (ConvertTo-Json -InputObject $acceptedConcurrentResult['record'] -Depth 20 -Compress) `
        -Actual (ConvertTo-Json -InputObject $record2AfterConcurrent[0] -Depth 20 -Compress)

    $stateBeforeTokenRun = ConvertTo-Json -InputObject $recordsAfterConcurrent -Depth 20 -Compress

    # Auto-generated token and ASPNETCORE_URLS fallback
    Stop-TestApi
    [Environment]::SetEnvironmentVariable('SELFACCOUNT_SYNC_TOKEN', $null, 'Process')
    [Environment]::SetEnvironmentVariable('SELFACCOUNT_API_URLS', $null, 'Process')
    Start-TestApi -LogPrefix 'api-run3'

    $tokenPath = Join-Path $script:TempDir 'api-token.txt'
    Assert-True -Name 'auto mode creates api-token.txt in the data dir' `
        -Condition (Test-Path -LiteralPath $tokenPath -PathType Leaf)
    $generatedToken = (Get-Content -Raw -LiteralPath $tokenPath).Trim()
    Assert-True -Name 'auto-generated token is 64 lowercase hex characters' `
        -Condition ($generatedToken -cmatch '^[0-9a-f]{64}$')
    Assert-True -Name 'auto-generated token differs from the dummy env token' `
        -Condition ($generatedToken -cne $script:TestToken)

    $tokenRunBody = ConvertTo-RequestBody -ClientId 'client-a' -Mutations @()
    $generatedTokenPull = Invoke-Api -Method POST -Path '/api/sync' `
        -Body $tokenRunBody -Token $generatedToken
    Assert-Equal -Name 'auto-generated token authenticates sync' `
        -Expected 200 -Actual $generatedTokenPull.StatusCode
    Assert-Equal -Name 'ASPNETCORE_URLS fallback run keeps same vaultId' `
        -Expected $script:VaultId -Actual $generatedTokenPull.Json['vaultId']
    Assert-Equal -Name 'auto-token run still returns persisted records' `
        -Expected $stateBeforeTokenRun `
        -Actual (ConvertTo-Json -InputObject @($generatedTokenPull.Json['records']) -Depth 20 -Compress)

    $dummyTokenAfterSwitch = Invoke-Api -Method POST -Path '/api/sync' `
        -Body $tokenRunBody -Token $script:TestToken
    Assert-Equal -Name 'old dummy token is rejected once token file mode is active' `
        -Expected 401 -Actual $dummyTokenAfterSwitch.StatusCode
    Assert-Equal -Name 'old dummy token rejection body is exact unauthorized JSON' `
        -Expected '{"error":"unauthorized"}' -Actual $dummyTokenAfterSwitch.Text

    Stop-TestApi
    $run3Stdout = [string]((Get-Content -Raw -LiteralPath (Join-Path $script:TempDir 'api-run3.stdout.log') -ErrorAction SilentlyContinue) -join '')
    $run3Stderr = [string]((Get-Content -Raw -LiteralPath (Join-Path $script:TempDir 'api-run3.stderr.log') -ErrorAction SilentlyContinue) -join '')
    Assert-True -Name 'first auto-token run logs the token file path' `
        -Condition ($run3Stdout.Contains('Generated a new sync token at'))
    Assert-True -Name 'auto-token run does not log the generated token value' `
        -Condition (-not $run3Stdout.Contains($generatedToken) -and -not $run3Stderr.Contains($generatedToken))

    # Reusing an existing api-token.txt: no regeneration or secret log
    Start-TestApi -LogPrefix 'api-run4'
    $tokenFromExistingFile = (Get-Content -Raw -LiteralPath $tokenPath).Trim()
    Assert-Equal -Name 'existing api-token.txt is reused unchanged' `
        -Expected $generatedToken -Actual $tokenFromExistingFile
    $tokenReusePull = Invoke-Api -Method POST -Path '/api/sync' `
        -Body $tokenRunBody -Token $tokenFromExistingFile
    Assert-Equal -Name 'reused file token authenticates sync' `
        -Expected 200 -Actual $tokenReusePull.StatusCode
    Assert-Equal -Name 'token-reuse run keeps same vaultId' `
        -Expected $script:VaultId -Actual $tokenReusePull.Json['vaultId']

    Stop-TestApi
    $run4Stdout = [string]((Get-Content -Raw -LiteralPath (Join-Path $script:TempDir 'api-run4.stdout.log') -ErrorAction SilentlyContinue) -join '')
    $run4Stderr = [string]((Get-Content -Raw -LiteralPath (Join-Path $script:TempDir 'api-run4.stderr.log') -ErrorAction SilentlyContinue) -join '')
    Assert-True -Name 'subsequent token-file run does not repeat the generation log' `
        -Condition (-not $run4Stdout.Contains('Generated a new sync token at'))
    Assert-True -Name 'subsequent run does not log the generated token value' `
        -Condition (-not $run4Stdout.Contains($generatedToken) -and -not $run4Stderr.Contains($generatedToken))
}
catch {
    $script:ExitCode = 1
    Write-Host "FAIL: integration test error: $($_.Exception.Message)"
    if ($_.ScriptStackTrace) {
        Write-Host $_.ScriptStackTrace
    }
}
finally {
    try {
        Stop-TestApi
    }
    catch {
        Write-Host "FAIL: cleanup could not stop the test API process: $($_.Exception.Message)"
        $script:ExitCode = 1
    }

    if ($null -ne $script:Http) {
        $script:Http.Dispose()
        $script:Http = $null
    }

    if ($script:EnvironmentSaved) {
        foreach ($name in $script:EnvironmentNames) {
            try {
                [Environment]::SetEnvironmentVariable($name, $script:SavedEnvironment[$name], 'Process')
            }
            catch {
                Write-Host "FAIL: cleanup could not restore environment variable $name"
                $script:ExitCode = 1
            }
        }
    }

    if ($script:TempDir -and (Test-Path -LiteralPath $script:TempDir)) {
        $resolvedTemp = [System.IO.Path]::GetFullPath($script:TempDir)
        $tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
        $leaf = Split-Path -Leaf $resolvedTemp
        if (-not ($leaf -like 'SelfAccountAPI-integration-*' -and
                $resolvedTemp.StartsWith($tempRoot, [System.StringComparison]::OrdinalIgnoreCase))) {
            Write-Host "FAIL: refusing to remove unexpected temp path: $resolvedTemp"
            $script:ExitCode = 1
        }
        else {
            $removed = $false
            for ($attempt = 0; $attempt -lt 10 -and -not $removed; $attempt++) {
                try {
                    Remove-Item -LiteralPath $resolvedTemp -Recurse -Force -ErrorAction Stop
                    $removed = $true
                }
                catch {
                    if ($attempt -lt 9) {
                        Start-Sleep -Milliseconds 200
                    }
                }
            }

            if (-not $removed) {
                Write-Host "FAIL: cleanup could not remove temp data dir: $resolvedTemp"
                $script:ExitCode = 1
            }
        }
    }
}

if ($script:ExitCode -eq 0) {
    Write-Host "PASS: SelfAccountAPI integration tests passed ($($script:ChecksPassed) checks). Log: $($script:LogPath)"
}
else {
    Write-Host "FAIL: SelfAccountAPI integration tests failed ($($script:ChecksPassed) checks passed before failure). Log: $($script:LogPath)"
}

try {
    Stop-Transcript | Out-Null
}
catch {
    Write-Warning "Could not stop transcript: $($_.Exception.Message)"
}

exit $script:ExitCode
