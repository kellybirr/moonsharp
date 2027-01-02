using System;
using NUnit.Framework;

namespace MoonSharp.Interpreter.Tests.EndToEnd
{
	/// <summary>
	/// An error that something catches must leave the VM's stacks as they were. If it doesn't, the code
	/// around the call reads the wrong values, so these check exact results.
	/// </summary>
	[TestFixture]
	public class ErrorRecoveryTests
	{
		private const string SETUP = @"
			local function bad() error('e') end
			local function clean(n) return n end
			local badlt = setmetatable({}, { __lt = bad })
			local badstr = setmetatable({}, { __tostring = bad })
			local badlen = setmetatable({}, { __len = bad })
			local badpairs = setmetatable({}, { __pairs = string.rep })
			";

		// Each one returns false first.
		[TestCase("pcall(table.sort, { 2, 1 }, bad)")]
		[TestCase("pcall(table.sort, { 3, 1, 2, 5, 4 }, bad)")]
		[TestCase("pcall(table.sort, { badlt, badlt })")]
		[TestCase("pcall(table.concat, badlen)")]
		[TestCase("pcall(string.gsub, 'x', 'x', bad)")]
		[TestCase("pcall(string.gsub, 'abc', '(.)(.)', bad)")]
		[TestCase("pcall(print, badstr)")]
		[TestCase("pcall(print, 1, 2, badstr)")]
		[TestCase("pcall(pairs, badpairs)")]
		[TestCase("pcall(bad)")]
		[TestCase("pcall(bad, 1, 2, 3)")]
		[TestCase("xpcall(table.sort, clean, { 2, 1 }, bad)")]
		[TestCase("xpcall(table.sort, bad, { 2, 1 }, bad)")]
		[TestCase("xpcall(string.gsub, clean, 'x', 'x', bad)")]
		[TestCase("xpcall(bad, clean)")]
		[TestCase("select(2, pcall(pcall, table.sort, { 2, 1 }, bad))")]
		[TestCase("select(2, pcall(function() return pcall(table.sort, { 2, 1 }, bad) end))")]
		[TestCase("pcall(string.gsub, 'x', 'x', function() pcall(table.sort, { 2, 1 }, bad) bad() end)")]
		[TestCase("pcall(string.gsub, 'x', 'x', function() string.gsub('x', 'x', bad) end)")]
		[TestCase("pcall(function() for k in setmetatable({}, { __iterator = bad }) do end end)")]
		[TestCase("coroutine.resume(coroutine.create(bad))")]
		[TestCase("coroutine.resume(coroutine.create(function() table.sort({ 2, 1 }, bad) end))")]
		[TestCase("pcall(function() coroutine.wrap(bad)() end)")]
		[TestCase("pcall(function() coroutine.wrap(function() string.gsub('x', 'x', bad) end)() end)")]
		[TestCase("pcall(string.gsub, 'x', 'x', function() coroutine.wrap(function() string.gsub('x', 'x', bad) end)() end)")]
		public void ACaughtError_LeavesTheValuesAroundItAlone(string call)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Options.DebugPrint = s => { };

			// as a statement, inside an expression, and among other arguments
			Assert.AreEqual(5050.0, script.DoString(SETUP +
				"local n = 0 for i = 1, 100 do n = n + i " + (call.StartsWith("select") ? "local _ = " : "") + call + " end return n").Number, call);
			Assert.AreEqual(5250.0, script.DoString(SETUP +
				"local n = 0 for i = 1, 100 do n = n + i + (" + call + " and 1 or 2) end return n").Number, call);
			Assert.AreEqual("1,false,3,4", script.DoString(SETUP +
				"local t = { 1, (" + call + "), 3, 4 } for i = 1, 4 do t[i] = tostring(t[i]) end return table.concat(t, ',')").String, call);
			Assert.AreEqual(5050.0, script.DoString(SETUP +
				"local function f(a, b, c) return a + c end local n = 0 for i = 1, 100 do n = n + f(i, (" + call + "), 0) end return n").Number, call);

			// the same in a coroutine that is suspended in between
			Assert.AreEqual(5250.0, script.DoString(SETUP +
				"local c = coroutine.wrap(function() for i = 1, 100 do coroutine.yield(i + (" + call + " and 1 or 2)) end end) " +
				"local n = 0 for i = 1, 100 do n = n + c() end return n").Number, call);
		}

		[Test]
		public void ACaughtError_KeepsItsMessage()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			DynValue res = script.DoString("return pcall(table.sort, { 2, 1 }, function() error('the reason') end)");
			Assert.AreEqual(2, res.Tuple.Length);
			Assert.IsFalse(res.Tuple[0].Boolean);
			StringAssert.Contains("the reason", res.Tuple[1].String);
		}

		// The VM's stacks hold 131,072 values, so anything left behind by each call would show.
		[TestCase("function f(a, b) error('e') end")]
		[TestCase("function f(a, b) string.gsub('x', 'x', function() error('e') end) end")]
		public void Host_CanCallAgainAfterCatchingAnError(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.DoString(code + " function sum(n) local t = 0 for i = 1, n do t = t + i end return t end");
			DynValue f = script.Globals.Get("f"), sum = script.Globals.Get("sum");

			for (int i = 0; i < 40000; i++)
			{
				try
				{
					script.Call(f, 1, 2);
					Assert.Fail("no error");
				}
				catch (ScriptRuntimeException) { }
			}

			Assert.AreEqual(5050.0, script.Call(sum, 100).Number);
		}

		[TestCase("while true do end")]
		[TestCase("local function f(n) if n == 0 then while true do end end return 1 + f(n - 1) end f(2000)")]
		[TestCase("local function f(n) if n == 0 then while true do end end string.gsub('x', 'x', function() f(n - 1) end) end f(10)")]
		[TestCase("pcall(string.gsub, 'x', 'x', function() while true do end end)")]
		[TestCase("xpcall(function() while true do end end, function() return 'stale handler' end)")]
		[TestCase("coroutine.wrap(function() string.gsub('x', 'x', function() while true do end end) end)()")]
		public void Host_CanCallAgainAfterATermination(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);

			for (int i = 0; i < 100; i++)
			{
				script.ExecutionLimits.Reset();
				script.ExecutionLimits.InstructionBudget = 50000;
				Assert.Throws<ScriptTerminationException>(() => script.DoString(code), code);

				script.ExecutionLimits.Reset();
				Assert.AreEqual(5050.0, script.DoString("local t = 0 for i = 1, 100 do t = t + i end return t").Number, code);

				ScriptRuntimeException ex = Assert.Throws<ScriptRuntimeException>(() => script.DoString("error('mine')"), code);
				StringAssert.EndsWith("mine", ex.DecoratedMessage, code);
			}
		}

		[Test]
		public void Host_CanCallAgainAfterTheVmStackRanOut()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);

			for (int i = 0; i < 3; i++)
			{
				Assert.Throws<IndexOutOfRangeException>(() => script.DoString("local function f() return 1 + f() end f()"));
				Assert.AreEqual(5050.0, script.DoString("local t = 0 for i = 1, 100 do t = t + i end return t").Number);
			}
		}

		// Past the tail call threshold, return h() used to replace the frame that marks where the callback
		// began. When h then failed, unwinding went on into the frames of the code around the callback.
		[TestCase("string.gsub('x', 'x', function() local function h() error('e') end return h() end)")]
		[TestCase("table.sort({ 2, 1 }, function() local function h() error('e') end return h() end)")]
		[TestCase("string.gsub('x', 'x', function() return error('e') end)")]
		[TestCase("string.gsub('x', 'x', function() local function h(n) if n == 0 then error('e') end return h(n - 1) end return h(100) end)")]
		public void ACaughtError_PastTheTailCallThreshold(string call)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);

			for (int i = 0; i < 3; i++)
			{
				Assert.AreEqual(17001.0, script.DoString(
					"local function f(n) if n == 0 then local ok = pcall(function() " + call + " end) return ok and 100 or 1 end " +
					"return 1 + f(n - 1) end return f(17000)").Number, call);
				Assert.AreEqual(5050.0, script.DoString("local t = 0 for i = 1, 100 do t = t + i end return t").Number, call);
			}
		}

		[TestCase("return f(1000000, 0)")]
		[TestCase("local r string.gsub('x', 'x', function() r = f(1000000, 0) end) return r")]
		[TestCase("local r string.gsub('x', 'x', function() return f(1000000, 0) .. '' end):gsub('.+', function(s) r = tonumber(s) end) return r")]
		[TestCase("return coroutine.wrap(function() return f(1000000, 0) end)()")]
		[TestCase("local function deep(n) if n == 0 then local r string.gsub('x', 'x', function() local function g() r = f(1000000, 0) return '' end return g() end) return r end return 0 + deep(n - 1) end return deep(17000)")]
		public void DeepTailCalls_StillRunInConstantStack(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			Assert.AreEqual(1000000.0, script.DoString(
				"function f(n, a) if n == 0 then return a end return f(n - 1, a + 1) end " + code).Number, code);
		}

		// A CLR function of the host's may catch anything, whatever kind of exception it is.
		[TestCase("error('e')")]
		[TestCase("throw()")]
		[TestCase("string.gsub('x', 'x', throw)")]
		[TestCase("string.gsub('x', 'x', function() throw() end)")]
		public void HostFunction_MayCatchAnError(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["throw"] = DynValue.NewCallback((ctx, args) => { throw new InvalidOperationException(); });
			script.Globals["try"] = DynValue.NewCallback((ctx, args) =>
			{
				try { ctx.Call(args[0]); }
				catch (Exception) { return DynValue.False; }
				return DynValue.True;
			});

			Assert.AreEqual(5250.0, script.DoString(
				"local n = 0 for i = 1, 100 do n = n + i + (try(function() " + code + " end) and 1 or 2) end return n").Number, code);
			Assert.AreEqual(5250.0, script.DoString(
				"local c = coroutine.wrap(function() local n = 0 for i = 1, 100 do n = n + i + (try(function() " + code + " end) and 1 or 2) coroutine.yield() end return n end) " +
				"for i = 1, 100 do c() end return c()").Number, code);
		}
	}
}
