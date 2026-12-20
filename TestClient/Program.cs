using System.Net.WebSockets;
using System.Text;

// Usage: dotnet run -- <resourceId> <token>
// (or set the TOKEN environment variable instead of passing the token)
var resource = args.Length > 0 ? args[0] : "4018-R1";
var token = args.Length > 1 ? args[1] : Environment.GetEnvironmentVariable("TOKEN");
if (string.IsNullOrEmpty(token))
{
    Console.WriteLine("Usage: dotnet run -- <resourceId> <token>");
    return;
}

var url = Environment.GetEnvironmentVariable("WS_URL") ?? "ws://localhost:5001/ws";
using var ws = new ClientWebSocket();
// The JWT travels in the handshake headers, so the server can reject us before the connection opens.
ws.Options.SetRequestHeader("Authorization", $"Bearer {token}");

try
{
    await ws.ConnectAsync(new Uri(url), CancellationToken.None);
    Console.WriteLine($"Connected to {url}");

    // One JSON message to subscribe to one resource
    var subscribe = Encoding.UTF8.GetBytes($"{{\"action\":\"subscribe\",\"resourceId\":\"{resource}\"}}");
    await ws.SendAsync(subscribe, WebSocketMessageType.Text, true, CancellationToken.None);
    Console.WriteLine($"Sent subscribe for {resource}. Waiting for messages (Ctrl+C to quit)...");

    // Same open connection: keep printing whatever the server pushes
    var buffer = new byte[4096];
    while (ws.State == WebSocketState.Open)
    {
        var result = await ws.ReceiveAsync(buffer, CancellationToken.None);
        if (result.MessageType == WebSocketMessageType.Close) break;
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {Encoding.UTF8.GetString(buffer, 0, result.Count)}");
    }
    Console.WriteLine("Connection closed.");
}
catch (WebSocketException e)
{
    Console.WriteLine($"WebSocket error: {e.Message}");
}
