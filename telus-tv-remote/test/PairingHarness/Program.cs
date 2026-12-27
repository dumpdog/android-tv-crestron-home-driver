// Standalone, no-Crestron-dependency check of the PairingRuntime protocol
// against real files on disk, before wiring it into either driver. Exercises
// both sides: an "owner" Endpoint (main driver role) and a plain
// PairingRuntime used the way the Utility driver will use it (Discover/
// Send/Cancel). Asserts at every step; any failure throws and prints, exit
// code non-zero.

using System;
using System.Collections.Generic;
using System.IO;
using AndroidTvRemote.Pairing;

string root = Path.Combine(Path.GetTempPath(), "pairing-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Console.WriteLine($"Using root: {root}");

int checks = 0;
void Assert(bool condition, string message)
{
    checks++;
    if (!condition)
    {
        throw new Exception($"FAILED check #{checks}: {message}");
    }
    Console.WriteLine($"  ok #{checks}: {message}");
}

try
{
    // --- Owner side: publish an idle session ---
    var ownerRuntime = new PairingRuntime(root);
    string ownerId = PairingPacket.NewId();
    var endpoint = ownerRuntime.CreateEndpoint(ownerId);

    var status = new Dictionary<string, string>
    {
        ["id"] = "Android TV",
        ["ip"] = "192.168.1.11",
        ["paired"] = "0",
        ["state"] = "idle",
        ["attempt"] = "",
        ["ack"] = ""
    };

    var requests = endpoint.Tick(status, activeAttempt: null, out bool cancelled);
    Assert(requests.Count == 0, "no requests pending on first tick");
    Assert(!cancelled, "nothing cancelled on first tick");

    // --- Utility side: discover it ---
    var utilityRuntime = new PairingRuntime(root);
    var boxes = utilityRuntime.Discover();
    Assert(boxes.Count == 1, $"discovered exactly one box (got {boxes.Count})");
    Assert(PairingPacket.Value(boxes[0], "id") == "Android TV", "discovered box has the right id");
    Assert(utilityRuntime.IsFresh(boxes[0]), "freshly-ticked box reports fresh");
    string boxFolder = PairingPacket.Value(boxes[0], "folder");
    Assert(boxFolder == endpoint.Name, "discovered folder matches endpoint name");

    // --- Utility side: request start_pairing ---
    string attempt = PairingPacket.NewId();
    string requestId = utilityRuntime.Send(boxFolder, "start_pairing", attempt, code: null);
    Assert(PairingPacket.IsId(requestId), "Send returned a valid request id");

    // --- Owner side: tick again, should see the request ---
    requests = endpoint.Tick(status, activeAttempt: null, out cancelled);
    Assert(requests.Count == 1, $"owner sees the start_pairing request (got {requests.Count})");
    Assert(PairingPacket.Value(requests[0], "operation") == "start_pairing", "request operation is start_pairing");
    Assert(PairingPacket.Value(requests[0], "attempt") == attempt, "request attempt id round-trips");
    Assert(endpoint.ClientActivity, "ClientActivity true after a real request");

    // Requests are one-shot: a second tick with nothing new should be empty.
    requests = endpoint.Tick(status, activeAttempt: null, out cancelled);
    Assert(requests.Count == 0, "request file was consumed, not seen twice");

    // --- Owner side: simulate moving to waiting_for_code and publish ---
    status["state"] = "waiting_for_code";
    status["attempt"] = attempt;
    endpoint.Tick(status, activeAttempt: attempt, out cancelled);

    boxes = utilityRuntime.Discover();
    Assert(PairingPacket.Value(boxes[0], "state") == "waiting_for_code", "utility sees updated state");

    // --- Utility side: submit a code ---
    string submitRequestId = utilityRuntime.Send(boxFolder, "submit_code", attempt, code: "ABC123");
    requests = endpoint.Tick(status, activeAttempt: attempt, out cancelled);
    Assert(requests.Count == 1, "owner sees the submit_code request");
    Assert(PairingPacket.Value(requests[0], "code") == "ABC123", "submitted code round-trips");
    Assert(!cancelled, "not cancelled during normal submit flow");

    // --- Utility side: cancel a (different, still-active) attempt ---
    string attempt2 = PairingPacket.NewId();
    utilityRuntime.Cancel(boxFolder, attempt2);
    status["attempt"] = attempt2;
    requests = endpoint.Tick(status, activeAttempt: attempt2, out cancelled);
    Assert(cancelled, "owner observes the cancel for the matching active attempt");

    // --- Owner side: dispose, session folder should be gone ---
    string sessionDir = ownerRuntime.Directory(endpoint.Name);
    endpoint.Dispose();
    Assert(!Directory.Exists(sessionDir), "session folder removed after Endpoint.Dispose()");

    boxes = utilityRuntime.Discover();
    Assert(boxes.Count == 0, "disposed session no longer discoverable");

    Console.WriteLine($"\nALL {checks} CHECKS PASSED");
    return 0;
}
catch (Exception ex)
{
    Console.WriteLine($"\n{ex}");
    return 1;
}
finally
{
    try { Directory.Delete(root, recursive: true); } catch { }
}
