using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace MoonSharp.Interpreter.Tests.EndToEnd
{
	/// <summary>
	/// Script functions that a library or host function calls back.
	/// </summary>
	[TestFixture]
	public class CallbackTests
	{
		private static Script NewScript()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);

			script.Globals["total"] = DynValue.NewCallback((ctx, args) =>
			{
				double sum = 0;
				for (int i = 1; i <= 3; i++)
					sum += ctx.Call(args[0], DynValue.NewNumber(i)).CastToNumber() ?? 1000;
				return DynValue.NewNumber(sum);
			});

			return script;
		}

		// A callback inside the callback used to make the yield that follows it look allowed.
		[TestCase("table.sort({ 3, 1, 2 }, function(a, b) nested() coroutine.yield() return a < b end)")]
		[TestCase("total(function(i) nested() coroutine.yield(5) return i end)")]
		[TestCase("string.gsub('x', 'x', function() nested() coroutine.yield('y') return 'z' end)")]
		[TestCase("string.gsub('x', 'x', function() pcall(string.gsub, 'x', 'x', error) coroutine.yield('y') end)")]
		[TestCase("tostring(setmetatable({}, { __tostring = function() nested() return 'x' end })) total(function() coroutine.yield(5) end)")]
		public void Yield_InACallback_IsAnError(string code)
		{
			code = "local function nested() string.gsub('x', 'x', function() end) end " + code;

			DynValue res = NewScript().DoString("return coroutine.resume(coroutine.create(function() " + code + " return 'finished' end))");
			Assert.IsFalse(res.Tuple[0].Boolean, code);
			StringAssert.EndsWith("attempt to yield across a CLR-call boundary", res.Tuple[1].String, code);

			ScriptRuntimeException ex = Assert.Throws<ScriptRuntimeException>(() => NewScript().DoString(code), code);
			Assert.AreEqual("attempt to yield from outside a coroutine", ex.Message, code);
		}

		[Test]
		public void Yield_InTheMainScript_IsAnErrorAfterACallbackToo()
		{
			ScriptRuntimeException ex = Assert.Throws<ScriptRuntimeException>(
				() => NewScript().DoString("string.gsub('x', 'x', function() end) coroutine.yield(1) return 'finished'"));
			Assert.AreEqual("attempt to yield from outside a coroutine", ex.Message);

			Assert.AreEqual("false,3", NewScript().DoString(
				"string.gsub('x', 'x', function() end) local ok = pcall(function() coroutine.yield(1) end) return tostring(ok) .. ',' .. (1 + 2)").String);
		}

		[Test]
		public void Yield_InTheCoroutineItself_StillWorksAfterACallback()
		{
			Assert.AreEqual(5250.0, NewScript().DoString(@"
				local c = coroutine.wrap(function()
					for i = 1, 100 do
						string.gsub('x', 'x', function() string.gsub('x', 'x', function() end) end)
						pcall(string.gsub, 'x', 'x', function() string.gsub('x', 'x', error) end)
						coroutine.yield(i + 2)
					end
				end)
				local n = 0 for i = 1, 100 do n = n + c() end return n").Number);
		}

		// A callback may run a whole coroutine of its own, and that one may yield.
		[Test]
		public void Yield_InACoroutineThatACallbackRuns_StillWorks()
		{
			Assert.AreEqual(66.0, NewScript().DoString(@"
				local function run()
					return total(function(i)
						local c = coroutine.wrap(function()
							string.gsub('x', 'x', function() end) coroutine.yield(i * 10) coroutine.yield(i)
						end)
						return c() + c()
					end)
				end
				return coroutine.wrap(run)()").Number);
		}

		private static Exception Termination()
		{
			Script script = new Script();
			script.ExecutionLimits.InstructionBudget = 1;
			return Assert.Throws<ScriptTerminationException>(() => script.DoString("return 1 + 1"));
		}

		[TestCase("return (string.gsub('1', '1', pairs))", "7")]
		[TestCase("return tostring(call(policy))", "7")]
		[TestCase("return call(policy, 1, 2)", "7:1:2")]
		[TestCase("return policy(1, 2)", "7:1:2")]
		[TestCase("return call(setmetatable({}, { __call = policy }), 1)", "7:table:1")]
		[TestCase("return setmetatable({}, { __call = policy })(1)", "7:table:1")]
		[TestCase("return call(setmetatable({ 5, 6 }, { __call = select }), 1)", "bad")]
		[TestCase("return call(setmetatable({ 5, 6 }, { __call = rawlen }))", "2")]
		public void Call_PassesTheObjectToItsCallMetamethod(string code, string expected)
		{
			Script script = NewScript();
			script.Globals["call"] = DynValue.NewCallback((ctx, args) => ctx.Call(args[0], args.GetArray(1)));
			script.Globals["rawlen"] = DynValue.NewCallback((ctx, args) => DynValue.NewNumber(args[0].Table.Length));

			code = @"
				policy = setmetatable({ rate = '7' }, { __call = function(self, ...)
					local r = self.rate or '0'
					for _, v in ipairs({ ... }) do r = r .. ':' .. (type(v) == 'table' and 'table' or tostring(v)) end
					return r
				end })
				getmetatable('').__pairs = setmetatable({ rate = '7' }, { __call = function(self) return self.rate or '0' end })
				" + code;

			if (expected == "bad")
				Assert.Throws<ScriptRuntimeException>(() => script.DoString(code), code);
			else
				Assert.AreEqual(expected, script.DoString(code).ToPrintString(), code);
		}

		private static void ThrowFromComparer(Exception ex)
		{
			throw ex;
		}

		// List.Sort wraps most of these, and takes an IndexOutOfRangeException for an inconsistent comparer.
		[Test]
		public void Sort_PassesOnWhateverItsComparerThrows()
		{
			Exception[] errors = new Exception[]
			{
				new InvalidOperationException("mine"), new ArgumentException("mine"), new IndexOutOfRangeException("mine"),
				new NullReferenceException("mine"), new KeyNotFoundException("mine"), new OperationCanceledException("mine"),
				new ScriptRuntimeException("mine"), Termination(),
				new InvalidOperationException("mine", new ScriptRuntimeException("inner")),
			};

			foreach (Exception error in errors)
			{
				foreach (string comparer in new string[] { "throw", "function(a, b) return throw(a, b) end" })
				{
					Script script = NewScript();
					int calls = 0;
					script.Globals["throw"] = DynValue.NewCallback((ctx, args) =>
					{
						if (++calls > 12)
							ThrowFromComparer(error);
						return DynValue.NewBoolean(args[0].Number < args[1].Number);
					});

					script.DoString("t = { 8, 7, 6, 5, 4, 3, 2, 1 }");
					Exception caught = Assert.Catch(() => script.DoString("table.sort(t, " + comparer + ")"));

					Assert.AreSame(error, caught, comparer);
					StringAssert.Contains("ThrowFromComparer", caught.StackTrace, comparer);
					Assert.AreEqual("8,7,6,5,4,3,2,1", script.DoString("return table.concat(t, ',')").String, comparer);
				}
			}
		}

		[Test]
		public void Sort_LeavesTheTableAloneWhenItsComparerFails()
		{
			Assert.AreEqual("false,8,7,6,5,4,3,2,1", NewScript().DoString(@"
				local t, n = { 8, 7, 6, 5, 4, 3, 2, 1 }, 0
				local ok = pcall(table.sort, t, function(a, b) n = n + 1 if n > 12 then error('e') end return a < b end)
				return tostring(ok) .. ',' .. table.concat(t, ',')").String);
		}

		[Test]
		public void Sort_StillSorts()
		{
			Assert.AreEqual("1,2,3,4,5,6,7,8|8,7,6,5,4,3,2,1|a,b,c", NewScript().DoString(@"
				local t = { 3, 8, 1, 7, 2, 6, 5, 4 } local s = { 'c', 'a', 'b' }
				table.sort(t) local r = table.concat(t, ',')
				table.sort(t, function(a, b) return a > b end) table.sort(s)
				return r .. '|' .. table.concat(t, ',') .. '|' .. table.concat(s, ',')").String);
		}
	}
}
