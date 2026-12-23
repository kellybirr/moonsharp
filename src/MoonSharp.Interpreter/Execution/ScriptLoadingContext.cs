using MoonSharp.Interpreter.Debugging;
using MoonSharp.Interpreter.Tree;

namespace MoonSharp.Interpreter.Execution
{
	class ScriptLoadingContext
	{
		public Script Script { get; private set; }
		public BuildTimeScope Scope { get; set; }
		public SourceCode Source { get; set; }
		public bool Anonymous { get; set; }
		public bool IsDynamicExpression { get; set; }
		public Lexer Lexer { get; set; }

		// Parsing, compiling and evaluating all recurse, and running out of thread stack ends the process.
		private const int MAX_LEVELS = 200;       // nested blocks and expressions, as in standard Lua
		private const int MAX_TREE_DEPTH = 2000;  // the same, plus every term of a chain such as 1 + 1 + 1 or a.b.c

		private int m_Level = 0;
		private int m_TreeDepth = 0; // of the deepest tree parsed so far at the current level

		public ScriptLoadingContext(Script s)
		{
			Script = s;
		}

		/// <summary>
		/// Starts a nested statement or expression. Pass the return value to <see cref="LeaveLevel"/>.
		/// </summary>
		public int EnterLevel()
		{
			if (++m_Level > MAX_LEVELS)
				throw TooManyLevels();

			int outerDepth = m_TreeDepth;
			m_TreeDepth = 0;
			return outerDepth;
		}

		public void LeaveLevel(int outerDepth)
		{
			--m_Level;
			AddTreeDepth(1);
			m_TreeDepth = System.Math.Max(m_TreeDepth, outerDepth);
		}

		/// <summary>
		/// Counts the terms of a chain: it is parsed in a loop, but its tree has a level for each term.
		/// </summary>
		public void AddTreeDepth(int terms)
		{
			m_TreeDepth += terms;

			if (m_TreeDepth > MAX_TREE_DEPTH)
				throw TooManyLevels();
		}

		private SyntaxErrorException TooManyLevels()
		{
			return new SyntaxErrorException(Lexer.Current, "chunk has too many syntax levels");
		}

	}
}
