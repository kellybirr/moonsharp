using System;

namespace MoonSharp.Interpreter
{
	/// <summary>
	/// Marks a module function that only hands back values the script already has, or constants, so the
	/// strings it returns are not charged to <see cref="ExecutionLimits.StringBudget"/>. Never use it on a
	/// function that can build a string: without it, a function's strings are charged.
	/// </summary>
	[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
	internal sealed class ReturnsExistingValuesAttribute : Attribute
	{
	}
}
