using System.Reflection;
using System.Text.Json;

namespace SkyrimPatcherMcp;

/// <summary>
/// Thrown by validation code to signal a user-facing input error together with a
/// stable, machine-readable <see cref="Reason"/> code. <see cref="ToolGuard"/> turns
/// it into a structured error payload the caller can act on. Prefer this over a bare
/// <see cref="ArgumentException"/> wherever the failure has a well-known cause the
/// agent (or a human tester) should be able to distinguish — unknown record type,
/// bad FormKey, plugin not found, a field that can't be set from text, a refused
/// provenance check, an unsupported game edition, and so on. (AUDIT M4.)
/// </summary>
public sealed class ToolInputException : Exception
{
    public string Reason { get; }

    public ToolInputException(string reason, string message) : base(message) => Reason = reason;
}

/// <summary>
/// Runs a tool body and converts any thrown exception into a structured JSON error
/// payload, instead of letting it bubble up to the MCP transport — which collapses
/// every exception to the opaque, undiagnostic string "An error occurred invoking
/// '&lt;tool&gt;'." with no detail (AUDIT M4). With this wrapper, every failure the
/// caller sees carries an explicit <c>reason</c> code and the original, actionable
/// <c>message</c>, and the server stays up. A failed call is reported in-band as a
/// normal tool result whose JSON has <c>error: true</c>, so the agent reliably reads
/// the real reason rather than a generic protocol error.
/// </summary>
internal static class ToolGuard
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — matches the tools' own serializer

    public static string Run(string tool, Func<string> body)
    {
        try
        {
            return body();
        }
        catch (Exception raw)
        {
            // Reflection (FieldInfo.SetValue, Activator.CreateInstance, typed DeepCopyIn delegates)
            // wraps the real fault in TargetInvocationException/TypeInitializationException, whose
            // own message is the useless "Exception has been thrown by the target of an invocation."
            // Unwrap to the innermost cause before classifying, so the caller sees what actually
            // went wrong rather than the reflection wrapper. (Bug 2/3.)
            // Full diagnostic to stderr (stdout is the MCP channel). This is the ground truth when a
            // call "fails opaquely" on the client: if this line appears in the server log the fault was
            // caught HERE; if instead the SDK logs the failure, it escaped the tool body. Either way the
            // real type, message, and stack are recorded. Safe: stderr is not part of the protocol.
            Console.Error.WriteLine($"[SkyrimPatcherMcp] '{tool}' faulted: {raw}");

            var ex = Unwrap(raw);
            return ex switch
            {
                ToolInputException tie => Error(tool, tie.Reason, tie.Message),
                FileNotFoundException => Error(tool, "not_found", ex.Message),
                DirectoryNotFoundException => Error(tool, "not_found", ex.Message),
                ArgumentException => Error(tool, "invalid_input", ex.Message),
                InvalidOperationException => Error(tool, "refused", ex.Message),
                // Last resort: never let the opaque MCP string be the only thing the caller gets.
                // Include the exception type so unexpected faults are at least diagnosable.
                _ => Error(tool, "internal_error", $"{ex.GetType().Name}: {ex.Message}"),
            };
        }
    }

    /// <summary>Peels reflection wrappers off to expose the exception the caller actually needs.</summary>
    private static Exception Unwrap(Exception ex) =>
        ex is TargetInvocationException or TypeInitializationException && ex.InnerException is { } inner
            ? Unwrap(inner)
            : ex;

    private static string Error(string tool, string reason, string message) =>
        JsonSerializer.Serialize(new
        {
            error = true,
            tool,
            reason,
            message,
        }, Json);
}
