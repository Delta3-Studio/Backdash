// Built instead of the sample when the EOS C# SDK is missing: see README.md

await Console.Error.WriteLineAsync(
    """
    The EOS C# SDK was not found.

    Download the EOS C# SDK from the Epic Developer Portal (https://dev.epicgames.com/portal), and copy its SDK folder
    (with the Bin and Source folders) to samples/integrations/EosConsole/EosSdk. Then build the sample again.
    """);

return 1;
