namespace NS2Pro.Core;

/// <summary>Physical controller buttons. These values are stored in user settings.</summary>
public enum RearButtonTarget
{
    None = 0,
    A = 1, B = 2, X = 3, Y = 4,
    L = 5, R = 6, ZL = 7, ZR = 8,
    Plus = 9, Minus = 10, LS = 11, RS = 12,
    Up = 13, Down = 14, Left = 15, Right = 16
}

public readonly record struct RearButtonMapping(RearButtonTarget GL, RearButtonTarget GR)
{
    public RearButtonMapping Normalized() => new(
        Enum.IsDefined(GL) ? GL : RearButtonTarget.None,
        Enum.IsDefined(GR) ? GR : RearButtonTarget.None);
}
