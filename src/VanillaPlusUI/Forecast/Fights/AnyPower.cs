using System;

using VanillaPlusUI.Core.Code;

namespace VanillaPlusUI.Forecast.Fights;

/// <summary>
///     Any power of exactly <paramref name="Kind"/>, whoever has it.
/// </summary>
internal sealed record AnyPower(Type Kind) : AnyOf(Kind)
{
    /// <inheritdoc/>
    public override bool MayBe(object other)
    {
        return other is Stub stub ? stub.Type?.IsAssignableFrom(Kind) != false : other.GetType() == Kind;
    }
}
