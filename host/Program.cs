using System.IO.Pipes;
using System.Text.Json;
using System.Collections.Concurrent;

// Chrome starts this process. Only the owning user can connect to the local pipe.
if (args.FirstOrDefault() != "chrome-extension://mimloadobohlokopelibdoijnmfkmkdp/") return;
const string pipeName = "RoadRadio.Chrome.V1";
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
var replies = new ConcurrentDictionary<string,TaskCompletionSource<byte[]>>();
var writeLock = new object();

async Task Serve(NamedPipeServerStream pipe) {
    using var connection = pipe;
    using var timeout = new CancellationTokenSource(5000);
    var token = timeout.Token;
    var id = Guid.NewGuid().ToString("N");
    try {
        byte[] size = new byte[4];
        await pipe.ReadExactlyAsync(size,token);
        var n = BitConverter.ToInt32(size);
        if (n is <=0 or >512) return;
        byte[] data = new byte[n];
        await pipe.ReadExactlyAsync(data,token);
        using var doc = JsonDocument.Parse(data);
        var cmd = doc.RootElement.GetProperty("cmd").GetString();
        if (cmd is not ("state" or "resume" or "select" or "pause" or "ensure" or "ping")) return;
        var key = doc.RootElement.GetProperty("key").GetString();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new {id,cmd,key});
        var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        replies[id] = reply;
        lock (writeLock) {
            output.Write(BitConverter.GetBytes(payload.Length));
            output.Write(payload);
            output.Flush();
        }
        var result = await reply.Task.WaitAsync(token);
        await pipe.WriteAsync(BitConverter.GetBytes(result.Length),token);
        await pipe.WriteAsync(result,token);
    } catch (Exception) { /* A disconnected client must not kill the browser host. */ }
    finally { replies.TryRemove(id,out _); }
}

async Task Listen() {
    while (true) {
        var pipe = new NamedPipeServerStream(pipeName,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try { await pipe.WaitForConnectionAsync(); }
        catch { pipe.Dispose(); throw; }
        _ = Serve(pipe);
    }
}
var listener = Listen();
var reader = Task.Run(()=>{
    var header = new byte[4];
    try {
        while (true) {
            input.ReadExactly(header);
            var size = BitConverter.ToInt32(header);
            if (size is <2 or >8192) break;
            var frame = new byte[size];
            input.ReadExactly(frame);
            using var doc=JsonDocument.Parse(frame);
            var id=doc.RootElement.GetProperty("id").GetString();
            if (id!=null && replies.TryGetValue(id,out var reply)) reply.TrySetResult(frame);
        }
    } catch (Exception) { /* Chrome closed the native port. */ }
});
await Task.WhenAny(listener,reader);
