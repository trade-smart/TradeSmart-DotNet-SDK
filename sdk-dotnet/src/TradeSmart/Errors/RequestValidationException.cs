using System.Collections.ObjectModel;

namespace TradeSmartOnline.Sdk.Errors;

/// <summary>
/// The parameters failed client-side validation; nothing was sent. <see cref="Errors"/> holds one entry per failed
/// check. The message starts with <c>"Invalid request parameters: "</c> and names the wire keys (or a cross-field
/// rule's message); it never contains a parameter value.
/// </summary>
public class RequestValidationException : TradeSmartException
{
    private const string Prefix = "Invalid request parameters: ";

    /// <summary>Creates the exception.</summary>
    /// <param name="errors">The failed checks (copied).</param>
    public RequestValidationException(IReadOnlyList<FieldError> errors)
        : this(Copy(errors), null)
    {
    }

    /// <summary>Creates the exception with a detail after the field names.</summary>
    /// <param name="errors">The failed checks (copied).</param>
    /// <param name="detail">A description added in parentheses; it never contains a value. It is redacted.</param>
    public RequestValidationException(IReadOnlyList<FieldError> errors, string detail)
        : this(Copy(errors), detail)
    {
    }

    private RequestValidationException(ReadOnlyCollection<FieldError> errors, string? detail)
        : base(Prefix + string.Join(", ", errors.Select(error => error.Name)) + (detail is null ? "" : " (" + detail + ")"))
    {
        Errors = errors;
    }

    /// <summary>The failed checks, one entry each.</summary>
    public IReadOnlyList<FieldError> Errors { get; }

    /// <summary>The exception for one failed field: <c>"Invalid request parameters: &lt;field&gt; (&lt;msg&gt;)"</c>.</summary>
    /// <param name="field">The wire key, such as <c>qty</c>.</param>
    /// <param name="type">A short machine-readable kind, such as <c>value_error</c>.</param>
    /// <param name="msg">An English description that never contains the value.</param>
    /// <returns>The exception, to throw.</returns>
    public static RequestValidationException Of(string field, string type, string msg)
    {
        FieldError[] errors = [new FieldError([field], msg, type)];
        return new RequestValidationException(errors, msg);
    }

    private static ReadOnlyCollection<FieldError> Copy(IReadOnlyList<FieldError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        FieldError[] copy = [.. errors];
        foreach (FieldError error in copy)
        {
            ArgumentNullException.ThrowIfNull(error, nameof(errors));
        }

        return new ReadOnlyCollection<FieldError>(copy);
    }
}
