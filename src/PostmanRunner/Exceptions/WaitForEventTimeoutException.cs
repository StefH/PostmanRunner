namespace PostmanRunner.Exceptions;

public sealed class WaitForEventTimeoutException(string message) : TimeoutException(message);