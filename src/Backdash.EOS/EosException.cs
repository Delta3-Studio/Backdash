namespace Backdash.EOS;

/// <summary>
///     Error returned by an EOS SDK call.
/// </summary>
public sealed class EosException : Exception
{
    /// <summary>
    ///     Initializes a new instance of the <see cref="EosException" /> class.
    /// </summary>
    public EosException(EosResult result) : base($"EOS call failed: {result}") => Result = result;

    /// <summary>
    ///     Initializes a new instance of the <see cref="EosException" /> class.
    /// </summary>
    public EosException(EosResult result, string message) : base(message) => Result = result;

    /// <summary>
    ///     The EOS result code.
    /// </summary>
    public EosResult Result { get; }
}
