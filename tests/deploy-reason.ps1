# deploy.ps1 has to show why a service refused a key, in Windows PowerShell 5.1 (what deploy.bat runs) and in 7.
# A small local server gives the answers of Twitch and GG.deals.
$tokens = $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot/../Account/cloud/deploy.ps1", [ref]$tokens, [ref]$errors)
if ($errors) { $errors; exit 1 }
$ast.FindAll({ $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -in 'Said', 'Reason' }, $true) | ForEach-Object { . ([scriptblock]::Create($_.Extent.Text)) }

$failed = 0
foreach ($case in @(
    @('{"success":false,"data":{"name":"Bad Request","message":"Invalid key.","code":400,"status":400}}', 'Invalid key. - *400*'),
    @('{"status":400,"message":"invalid client"}', 'invalid client - *400*'),
    @('<html>', '*400*'))) {
    $listener = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $port = $listener.LocalEndpoint.Port
    $server = [PowerShell]::Create().AddScript({
        param($listener, $body)
        $client = $listener.AcceptTcpClient(); $stream = $client.GetStream()
        $null = $stream.Read((New-Object byte[] 4096), 0, 4096)
        $bytes = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 400 Bad Request`r`nContent-Type: application/json`r`nContent-Length: $($body.Length)`r`nConnection: close`r`n`r`n$body")
        $stream.Write($bytes, 0, $bytes.Length); $client.Close()
    }).AddArgument($listener).AddArgument($case[0])
    $running = $server.BeginInvoke()
    $got = try { Invoke-RestMethod -Uri "http://127.0.0.1:$port/" -TimeoutSec 20; 'no error' } catch { Reason $_ }
    $null = $server.EndInvoke($running); $listener.Stop()
    if ($got -like $case[1]) { "ok   $got" } else { "FAIL $got (expected $($case[1]))"; $failed++ }
}
exit $failed
