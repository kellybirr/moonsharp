using System.Threading;

namespace MoonSharp.Interpreter
{
	/// <summary>
	/// Host-set per-Script limits on execution and memory.
	/// When a limit trips, a <see cref="ScriptTerminationException"/> is thrown; script code
	/// cannot intercept it — pcall/xpcall only handle ScriptRuntimeException, coroutine.resume
	/// rethrows it, and debug.debug() re-raises it rather than swallowing it.
	/// Counting is cumulative for the Script instance until <see cref="Reset"/> is called.
	///
	/// Configure limits BEFORE calling into the script: the loop snapshots whether checking is
	/// enabled when execution begins, so a budget or token installed on an already-running,
	/// initially-unlimited execution takes effect only on the next call (cancelling an
	/// already-installed token during execution works). Assign the properties before execution
	/// and, for concurrency, only ever call <c>Cancel()</c> on an already-installed token source;
	/// mutating the properties from another thread while a script runs is not supported.
	///
	/// Enforcement is by VM instruction, so it preempts only Lua code: a blocking or long-running
	/// CLR callback the script invokes is not interrupted by the instruction counter. A host that
	/// exposes such callbacks should make them observe <see cref="CancellationToken"/> (or their
	/// own timeout) so a stuck callback cannot outlast the run.
	///
	/// The three memory caps work together: <see cref="MaxStringLength"/> bounds one string,
	/// <see cref="StringBudget"/> bounds many strings, and <see cref="TableEntryBudget"/> bounds
	/// tables, functions and the rest. Set all three. They are read where the memory is taken, not
	/// in the instruction loop, so they apply as soon as they are set. The two budgets are
	/// cumulative: they count what was built, not what is still held, and count nothing while null.
	/// </summary>
	public sealed class ExecutionLimits
	{
		/// <summary>Max VM instructions across the Script's executions; null = unlimited.</summary>
		public long? InstructionBudget { get; set; }

		/// <summary>Checked every 1024 instructions; cancellation terminates the script.</summary>
		public CancellationToken CancellationToken { get; set; }

		/// <summary>
		/// The longest string a script may build, in characters; null = unlimited. Checked before the
		/// memory is taken. A longer string that the host supplies can still be read and passed around.
		/// </summary>
		public int? MaxStringLength { get; set; }

		/// <summary>
		/// Total characters of every string the script builds; null = unlimited. Strings a CLR function
		/// returns are counted each time, including existing ones handed back by next, select and the like.
		/// </summary>
		public long? StringBudget { get; set; }

		/// <summary>
		/// Total new table entries across all tables; null = unlimited. Every new table and every new
		/// function counts as one entry too. Overwriting an entry is free. Other memory a script can hold
		/// is charged at about its size in entries: long value lists (varargs, table.unpack, string.byte),
		/// captured variables, coroutines, and source compiled with load or the dynamic module. Tables the
		/// host creates or fills for this Script while the budget is set are counted as well.
		/// </summary>
		public long? TableEntryBudget { get; set; }

		// What other allocations cost in table entries. An entry takes about 200 bytes on 64-bit.
		private const int VALUES_PER_ENTRY = 4;       // a DynValue and its slot: about 50 bytes
		private const int FREE_LIST_LENGTH = 32;      // ordinary argument lists are not counted
		private const int COROUTINE_ENTRIES = 10000;  // two preallocated stacks: 2 MB
		private const int SOURCE_ENTRIES = 10;        // per compiled source, plus one per character

		internal long ExecutedInstructions;
		private long m_BuiltCharacters;
		private long m_AddedEntries;

		/// <summary>Instructions executed since construction or the last Reset().</summary>
		public long Executed { get { return ExecutedInstructions; } }

		internal bool Enabled
		{
			get { return InstructionBudget.HasValue || CancellationToken.CanBeCanceled; }
		}

		/// <summary>Clears the instruction, string and table entry counters.</summary>
		public void Reset()
		{
			ExecutedInstructions = 0;
			m_BuiltCharacters = 0;
			m_AddedEntries = 0;
		}

		/// <summary>
		/// Throws if a string of this length may not be built. Call it before taking the memory. It only
		/// checks: the string is charged to the budget when it reaches the script.
		/// </summary>
		internal void CheckStringLength(long length)
		{
			int? max = MaxStringLength;
			if (max.HasValue && length > max.Value)
				throw new ScriptTerminationException("string length limit exceeded ({0} characters)", max.Value);

			long? budget = StringBudget;
			if (budget.HasValue && length > budget.Value - m_BuiltCharacters)
				throw StringBudgetExceeded(budget.Value);
		}

		/// <summary>Charges characters to the string budget.</summary>
		internal void ChargeCharacters(long count)
		{
			long? budget = StringBudget;
			if (budget.HasValue && (m_BuiltCharacters += count) > budget.Value)
				throw StringBudgetExceeded(budget.Value);
		}

		/// <summary>Charges a string, or every string in a tuple, to the string budget.</summary>
		internal void ChargeStrings(DynValue value)
		{
			if (!StringBudget.HasValue || value == null)
				return;

			if (value.Type == DataType.String && value.String != null)
			{
				ChargeCharacters(value.String.Length);
			}
			else if (value.Type == DataType.Tuple)
			{
				foreach (DynValue item in value.Tuple)
					ChargeStrings(item);
			}
		}

		/// <summary>Charges new table entries, or other memory worth that many entries.</summary>
		internal void ChargeEntries(long count)
		{
			long? budget = TableEntryBudget;
			if (budget.HasValue && (m_AddedEntries += count) > budget.Value)
				throw new ScriptTerminationException("table entry budget exceeded ({0} entries)", budget.Value);
		}

		/// <summary>Charges a list of values that is held outside a table. Short lists are free.</summary>
		internal void ChargeValueList(long count)
		{
			if (count > FREE_LIST_LENGTH)
				ChargeEntries(count / VALUES_PER_ENTRY);
		}

		/// <summary>Charges a new function and the variables it captures.</summary>
		internal void ChargeFunction(int upvalueCount)
		{
			ChargeEntries(1 + upvalueCount / VALUES_PER_ENTRY);
		}

		/// <summary>Charges a new coroutine.</summary>
		internal void ChargeCoroutine()
		{
			ChargeEntries(COROUTINE_ENTRIES);
		}

		/// <summary>Charges source text that a script compiles.</summary>
		internal void ChargeSource(string source)
		{
			ChargeEntries(SOURCE_ENTRIES + (long)source.Length);
		}

		private static ScriptTerminationException StringBudgetExceeded(long budget)
		{
			return new ScriptTerminationException("string budget exceeded ({0} characters)", budget);
		}
	}
}
