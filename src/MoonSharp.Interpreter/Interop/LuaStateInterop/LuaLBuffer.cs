// Disable warnings about XML documentation
#pragma warning disable 1591

using System.Text;

namespace MoonSharp.Interpreter.Interop.LuaStateInterop
{
	public class LuaLBuffer 
	{
		private readonly ExecutionLimits m_Limits;

		public StringBuilder StringBuilder { get; private set; }
		public LuaState LuaState { get; private set; }

		public LuaLBuffer(LuaState l)
		{
			StringBuilder = new StringBuilder();
			LuaState = l;
			m_Limits = l.ExecutionContext.GetScript().ExecutionLimits;
		}

		/// <summary>Checks the script's string limits before this many characters are appended.</summary>
		internal void CheckAppend(long count)
		{
			m_Limits.CheckStringLength(StringBuilder.Length + count);
		}

	}
}
