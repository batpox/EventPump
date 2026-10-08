namespace EventPumpCore;

/// <summary>Distinguishes recoverable request and callback failures from fatal process failures.</summary>
internal static class ExceptionPolicy
{
    internal static bool IsRecoverable(Exception exception) =>
        exception is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;
}
