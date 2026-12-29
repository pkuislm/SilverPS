namespace SilverPalace.Game;

public sealed class RuleViolation(string code) : Exception(code)
{
    public string Code { get; } = code;
    public int? ProtocolCode { get; }

    public RuleViolation(int result) : this($"protocol_{result}") => ProtocolCode = result;
    public RuleViolation(Pb.Network.EnmTextCode result) : this((int)result) { }
}
