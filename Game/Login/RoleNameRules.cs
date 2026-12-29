using System.Globalization;
using Pb.Resource;
using SilverPalace.Resource;

namespace SilverPalace.Game.Login;

internal sealed class RoleNameRules(ITableManager tables)
{
    private readonly P_ValidCodePointTable[] _allowed = tables.Rows<P_ValidCodePointTable>().ToArray();
    private readonly P_NumberCodePointTable[] _numbers = tables.Rows<P_NumberCodePointTable>().ToArray();
    private readonly uint _lengthLimit = Limit(tables, "NameLengthLimit");
    private readonly uint _digitLimit = Limit(tables, "NameNumberLengthLimit");

    private static uint Limit(ITableManager tables, string name) =>
        uint.Parse(tables.Rows("C_CreateRoleConfig").Single(r => r.GetText("Key") == name).GetText("Value"),
            CultureInfo.InvariantCulture);

    public void Validate(string name)
    {
        uint width = 0, digits = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            var code = (uint)rune.Value;
            var match = Array.Find(_allowed, row => code >= row.CodePointBegin && code <= row.CodePointEnd)
                ?? throw new RuleViolation("invalid_name");
            width += match.CharLength;
            if (Array.Exists(_numbers, row => code >= row.CodePointBegin && code <= row.CodePointEnd)) digits++;
        }
        if (width == 0) throw new RuleViolation("invalid_name");
        if (width > _lengthLimit) throw new RuleViolation("name_too_long");
        if (digits > _digitLimit) throw new RuleViolation("too_many_digits");
    }
}
