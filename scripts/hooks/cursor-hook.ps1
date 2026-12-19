# Cursor hook for beforeShellExecution and beforeMCPExecution.
# Sends Cursor's hook JSON to the local DeskPanel agent and prints the answer.
# When the agent is not running or no phone answers, prints {} so Cursor keeps its normal behaviour.
$ErrorActionPreference = "Stop"
$payload = [Console]::In.ReadToEnd()
try {
    $response = Invoke-WebRequest -UseBasicParsing -Method Post `
        -Uri "http://127.0.0.1:8765/api/v1/hooks/cursor" `
        -ContentType "application/json" `
        -Body $payload `
        -TimeoutSec 35
    if ($response.Content) { $response.Content } else { "{}" }
} catch {
    "{}"
}
