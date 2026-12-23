using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace MoonSharp.Interpreter.Tests.EndToEnd
{
	[TestFixture]
	public class ExecutionLimitsTests
	{
		[Test]
		public void InstructionBudget_TripsOnInfiniteLoop()
		{
			Script script = new Script(CoreModules.Preset_HardSandbox);
			script.ExecutionLimits.InstructionBudget = 100000;
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(
				() => script.DoString("while true do end"));
			StringAssert.Contains("instruction budget exceeded", ex.Message);
		}

		[Test]
		public void Termination_CannotBeSwallowedByPcall()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox); // pcall available
			script.ExecutionLimits.InstructionBudget = 100000;
			Assert.Throws<ScriptTerminationException>(() => script.DoString(
				"local ok, err = pcall(function() while true do end end) return 'survived'"));
		}

		[Test]
		public void Termination_CannotBeSwallowedByXpcall()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.InstructionBudget = 100000;
			Assert.Throws<ScriptTerminationException>(() => script.DoString(
				"local ok, err = xpcall(function() while true do end end, function(e) return e end) return 'survived'"));
		}

		[Test]
		public void CancellationToken_TripsRunningScript()
		{
			Script script = new Script(CoreModules.Preset_HardSandbox);
			CancellationTokenSource cts = new CancellationTokenSource();
			cts.Cancel();
			script.ExecutionLimits.CancellationToken = cts.Token;
			Assert.Throws<ScriptTerminationException>(() => script.DoString(
				"local x = 0 for i = 1, 100000 do x = x + i end return x"));
		}

		[Test]
		public void NoLimits_BehaviorUnchanged()
		{
			Script script = new Script(CoreModules.Preset_HardSandbox);
			DynValue res = script.DoString("local x = 0 for i = 1, 1000 do x = x + i end return x");
			Assert.AreEqual(500500.0, res.Number);
		}

		[Test]
		public void Termination_CarriesDecoratedSourceLocation()
		{
			Script script = new Script(CoreModules.Preset_HardSandbox);
			script.ExecutionLimits.InstructionBudget = 50000;
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(
				() => script.DoString("\nwhile true do end"));
			Assert.IsNotNull(ex.DecoratedMessage);
			StringAssert.Contains("instruction budget exceeded", ex.DecoratedMessage);
		}

		[Test]
		public void Reset_AllowsReuseAfterConsumption()
		{
			Script script = new Script(CoreModules.Preset_HardSandbox);
			script.ExecutionLimits.InstructionBudget = 200000;
			script.DoString("local x = 0 for i = 1, 100 do x = x + i end");
			Assert.Greater(script.ExecutionLimits.Executed, 0);
			script.ExecutionLimits.Reset();
			DynValue res = script.DoString("return 1 + 1");
			Assert.AreEqual(2.0, res.Number);
		}

		// Reports a breach however deep in the script it happens.
		private static ScriptTerminationException AssertTerminates(Script script, string code, string message)
		{
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(() => script.DoString(code), code);
			StringAssert.Contains(message, ex.Message, code);
			Assert.IsNotNull(ex.DecoratedMessage, code);
			return ex;
		}

		[TestCase("local s = 'x' while true do s = s .. s end")]
		[TestCase("local s = string.rep('x', 2000)")]
		[TestCase("local t = {} for i = 1, 200 do t[i] = 'xxxxxxxxxx' end return table.concat(t)")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', 'yyyyyyyyyy')")]
		public void MaxStringLength_StopsEveryWayOfBuildingAString(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(() => script.DoString(code));
			StringAssert.Contains("string length limit exceeded (1000 characters)", ex.Message);
		}

		[TestCase("return string.rep('x', 1e300)")]
		[TestCase("return string.rep('x', 400, 'yy')")]
		[TestCase("return ('x'):rep(600) .. ('y'):rep(600)")]
		[TestCase("return table.concat({ 'a', 'b', 'c' }, string.rep('x', 600))")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', '%0%0')")]
		[TestCase("return string.gsub(string.rep('x', 900), '(x)', '%1%1')")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', { x = 'yy' })")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', function() return 'yy' end)")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', string.rep('y', 900))")]
		[TestCase("local s = string.rep('x', 600) return string.format('%s%s', s, s)")]
		[TestCase("return string.format('%q', string.rep('\\n', 600))")]
		[TestCase("return string.format(string.rep('%99d', 20), 1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1)")]
		[TestCase("local t = {} for i = 1, 1001 do t[i] = 65 end return string.char(table.unpack(t))")]
		[TestCase("return os.date(string.rep('%c', 400))")]
		[TestCase("local t = { 1 } for i = 1, 40 do t = { t, t } end return json.serialize(t)")]
		[TestCase("return json.serialize({ string.rep('\\n', 900) })")]
		[TestCase("local s = string.rep('x', 999) for i = 1, 5 do s = s .. integer(1) end")]
		[TestCase("local s = string.rep('x', 999) for i = 1, 5 do s = decimal('1.5') .. s end")]
		[TestCase("s = string.rep('x', 900) return dynamic.eval('#(s .. s .. s)')")]
		[TestCase("local s = string.rep('x', 600) print(s, s)")]
		[TestCase("local e = string.rep('x', 900) while true do local ok, m = pcall(function() error(e) end) e = m end")]
		[TestCase("local s = string.rep('x', 600) xpcall(function() error('a') end, function() return s, s end)")]
		[TestCase("local s = string.rep('x', 600) xpcall(function() error(s) end, error)")]
		[TestCase("local t = { string.rep('x', 900) } for i = 1, 3 do t[2] = (t[1]) table.sort(t, function(a, b) return #(a .. b) > 0 end) end")]
		public void MaxStringLength_CoversTheStandardLibrary(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Options.DebugPrint = s => { };
			script.ExecutionLimits.MaxStringLength = 1000;
			AssertTerminates(script, code, "string length limit exceeded (1000 characters)");
		}

		[Test]
		public void MaxStringLength_CoversLoadedAndDumpedCode()
		{
			Script script = new Script(CoreModules.Preset_Default);
			script.ExecutionLimits.MaxStringLength = 1000;
			AssertTerminates(script, "load(function() return string.rep(' ', 900) end)", "string length limit exceeded");
			AssertTerminates(script, "string.dump(function() " + string.Concat(Enumerable.Repeat("a = 1 ", 200)) + "end)",
				"string length limit exceeded");
		}

		[Test]
		public void MaxStringLength_AllowsAStringOfExactlyTheLimit()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			DynValue res = script.DoString(@"
				local s = string.rep('x', 1000)
				local t = {} for i = 1, 100 do t[i] = 'xxxxxxxxxx' end
				assert(#table.concat(t) == 1000)
				assert(#string.gsub(s, 'x', 'y') == 1000)
				assert(#string.format('%s', s) == 1000)
				assert(#string.upper(s) == 1000 and #s:reverse() == 1000)
				return #(string.rep('x', 500) .. string.rep('x', 500))");
			Assert.AreEqual(1000.0, res.Number);
		}

		[Test]
		public void MaxStringLength_LeavesLongerHostStringsAlone()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			script.Globals["long"] = new string('x', 5000);
			DynValue res = script.DoString("local n for k, v in pairs({ long }) do n = #v end return n + #(select(1, long))");
			Assert.AreEqual(10000.0, res.Number);
		}

		[Test]
		public void StringBudget_StopsManyStringsHeldInATable()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			script.ExecutionLimits.StringBudget = 50000;
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(() => script.DoString(
				"local s = string.rep('x', 900) local t = {} for i = 1, 1000 do t[i] = s .. i end"));
			StringAssert.Contains("string budget exceeded (50000 characters)", ex.Message);
		}

		// Each keeps 100 strings (or copies) of about 900 characters.
		[TestCase("for i = 1, 100 do t[i] = string.rep('x', 900) end")]
		[TestCase("for i = 1, 100 do t[i] = string.upper(s) end")]
		[TestCase("for i = 1, 100 do t[i] = string.lower(s) end")]
		[TestCase("for i = 1, 100 do t[i] = string.reverse(s) end")]
		[TestCase("for i = 1, 100 do t[i] = string.sub(s, 2) end")]
		[TestCase("for i = 1, 100 do t[i] = string.format('%s', s) end")]
		[TestCase("for i = 1, 100 do t[i] = string.gsub(s, 'x', 'y') end")]
		[TestCase("for i = 1, 100 do local _ _, _, t[i] = string.find(s, '(x+)') end")]
		[TestCase("for i = 1, 100 do t[i] = string.match(s, 'x+') end")]
		[TestCase("for i = 1, 100 do for w in string.gmatch(s, 'x+') do t[i] = w end end")]
		[TestCase("for i = 1, 100 do t[i] = string.gmatch(s, 'y') end")]
		[TestCase("for i = 1, 100 do t[i] = table.concat({ s, 'y' }) end")]
		[TestCase("for i = 1, 100 do t[i] = json.serialize({ s }) end")]
		[TestCase("local j = json.serialize({ s }) for i = 1, 100 do t[i] = json.parse(j, false) end")]
		[TestCase("for i = 1, 100 do t[i] = dynamic.eval('s .. 1') end")]
		[TestCase("local e = dynamic.prepare('${ s .. 1 }') for i = 1, 100 do t[i] = dynamic.eval(e) end")]
		[TestCase("for i = 1, 100 do t[i] = s .. integer(1) end")]
		[TestCase("for i = 1, 100 do local _, r = pcall(string.upper, s) t[i] = r end")]
		[TestCase("for i = 1, 100 do local _, r = pcall(function() error(s) end) t[i] = r end")]
		[TestCase("for i = 1, 100 do local _, r = xpcall(function() error(s) end, string.upper) t[i] = r end")]
		[TestCase("getmetatable('').__iterator = string.gsub getmetatable('').__call = function(f) t[#t + 1] = f end"
			+ " for i = 1, 100 do for a in s, 'x', 'y' do end end")]
		public void StringBudget_CoversTheStandardLibrary(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.StringBudget = 50000;
			AssertTerminates(script, "t = {} s = string.rep('x', 900) " + code, "string budget exceeded (50000 characters)");
		}

		[TestCase("return string.rep('x', 1e300)")]
		[TestCase("return string.gsub(string.rep('x', 900), 'x', string.rep('y', 900))")]
		public void StringBudget_StopsOneHugeStringBeforeItIsBuilt(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.StringBudget = 50000;
			AssertTerminates(script, code, "string budget exceeded (50000 characters)");
		}

		[Test]
		public void StringBudget_ChargesEachStringOnce()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.StringBudget = 3000;
			// 1000 from rep, 1000 from the join, 1000 from gsub
			script.DoString("local s = string.rep('x', 1000) s = '' .. s s = string.gsub(s, 'x', 'y')");
			AssertTerminates(script, "return 'a' .. 'b'", "string budget exceeded (3000 characters)");
		}

		[TestCase("local t = {} for i = 1, 1000 do t[i] = i end")]
		[TestCase("local t = {} for i = 1, 1000 do t['k' .. i] = i end")]
		[TestCase("local t = {} for i = 1, 1000 do t = { t } end")]
		[TestCase("local t = {} for i = 1, 1000 do t = setmetatable({}, t) end")]      // a chain with no entries
		[TestCase("local f for i = 1, 1000 do local g = f; f = function() return g end end")]
		public void TableEntryBudget_CountsNewEntriesAcrossTables(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 500;
			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(() => script.DoString(code));
			StringAssert.Contains("table entry budget exceeded (500 entries)", ex.Message);
		}

		[TestCase("local t = {} for i = 1, 1000 do t[i] = nil end")]
		[TestCase("local t = {} for i = 1, 1000 do rawset(t, -i, i) end")]
		[TestCase("local t = {} for i = 1, 1000 do table.insert(t, i) end")]
		[TestCase("local t = ${} for i = 1, 1000 do t[i] = i end")]                    // a prime table has no owner script
		[TestCase("local t = ${} for i = 1, 1000 do t = ${ t } end")]
		[TestCase("local t = { string.byte(string.rep('x', 1000), 1, -1) }")]
		[TestCase("local t = {} for i = 1, 100 do t[i] = table.pack(1, 2, 3, 4, 5, 6, 7) end")]
		[TestCase("return json.parse('[' .. string.rep('1,', 1000) .. '1]', false)")]
		[TestCase("return json.parse(string.rep('[ ', 600) .. string.rep('] ', 600), false)")]
		[TestCase("for i = 1, 100 do os.date('*t') end")]
		[TestCase("local e = dynamic.prepare('${ 1, 2, 3, 4, 5, 6, 7 }') for i = 1, 100 do dynamic.eval(e) end")]
		[TestCase("local s = '1' .. string.rep('+1', 200) for i = 1, 10 do dynamic.prepare(s) end")]
		[TestCase("local s = '1' .. string.rep('+1', 200) for i = 1, 10 do dynamic.eval(s) end")]
		[TestCase("return table.unpack({}, 1, 1000000)")]
		[TestCase("return table.unpack(setmetatable({}, { __len = function() return 1000000 end }))")]
		[TestCase("table.sort(setmetatable({}, { __len = function() return 1000000 end }))")]
		[TestCase("return string.byte(string.rep('x', 10000), 1, -1)")]
		[TestCase("return string.unicode(string.rep('x', 10000), 1, -1)")]
		[TestCase("local function f(...) return 1 + f(...) end f(string.byte(string.rep('x', 200), 1, -1))")]
		[TestCase("coroutine.create(function() end)")]
		[TestCase("coroutine.wrap(function() end)")]
		[TestCase("local f = print for i = 1, 1000 do f = coroutine.wrap(f) end")]     // a chain with no entries
		public void TableEntryBudget_CoversOtherWaysOfHoldingMemory(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 500;
			AssertTerminates(script, code, "table entry budget exceeded (500 entries)");
		}

		[Test]
		public void TableEntryBudget_CountsAFunctionByWhatItCaptures()
		{
			string names = string.Join(", ", Enumerable.Range(1, 100).Select(i => "v" + i));
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 500;
			AssertTerminates(script, "local " + names + " for i = 1, 100 do local f = function() return " + names + " end end",
				"table entry budget exceeded (500 entries)");
		}

		[Test]
		public void TableEntryBudget_CountsLoadedCode()
		{
			Script script = new Script(CoreModules.Preset_Default);
			script.ExecutionLimits.TableEntryBudget = 500;
			AssertTerminates(script, "for i = 1, 100 do load('return 1') end", "table entry budget exceeded (500 entries)");
		}

		[Test]
		public void TableEntryBudget_CountsValuesACoroutineHandsBack()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 20000; // room for one coroutine
			AssertTerminates(script, @"
				local co = coroutine.wrap(function(...) while true do coroutine.yield(...) end end)
				local function f() return 1 + select('#', co(), f()) end
				co(string.byte(string.rep('x', 4000), 1, -1))
				f()", "table entry budget exceeded (20000 entries)");
		}

		[Test]
		public void TableEntryBudget_DoesNotCountOverwrites()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 500;
			DynValue res = script.DoString(
				"local t = {} for n = 1, 100 do for i = 1, 100 do t[i] = n end end return t[1] + t[100]");
			Assert.AreEqual(200.0, res.Number);
		}

		[Test]
		public void TableEntryBudget_DoesNotCountShortLists()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 100;
			DynValue res = script.DoString(@"
				local function sum(...) local a, b, c, d, e = ... return a + b + c + d + e end
				local t, n = { 1, 2, 3, 4, 5 }, 0
				for i = 1, 1000 do n = n + sum(table.unpack(t)) + string.byte('a') end
				table.sort(t)
				return n");
			Assert.AreEqual(112000.0, res.Number);
		}

		[TestCase("string.rep('x', 2000)", "string length limit exceeded")]
		[TestCase("for i = 1, 100 do local s = string.rep('x', 900) .. i end", "string budget exceeded")]
		[TestCase("local t = {} for i = 1, 1000 do t[i] = i end", "table entry budget exceeded")]
		public void Caps_CannotBeSwallowedByPcall(string body, string message)
		{
			string[] wrappers =
			{
				"pcall(function() {0} end) return 'survived'",
				"xpcall(function() {0} end, function(e) return e end) return 'survived'",
				"pcall(string.gsub, 'x', 'x', function() {0} end) return 'survived'",
				"pcall(table.sort, {{ 1, 2, 3 }}, function(a, b) {0} return a < b end) return 'survived'",
				"xpcall(function() error('x') end, function(e) {0} return e end) return 'survived'",
			};

			foreach (string wrapper in wrappers)
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);
				script.ExecutionLimits.MaxStringLength = 1000;
				script.ExecutionLimits.StringBudget = 50000;
				script.ExecutionLimits.TableEntryBudget = 500;
				AssertTerminates(script, string.Format(wrapper, body), message);
			}
		}

		[TestCase("string.rep('x', 2000)", "string length limit exceeded")]
		[TestCase("for i = 1, 100 do local s = string.rep('x', 900) .. i end", "string budget exceeded")]
		public void Caps_CannotBeSwallowedByACoroutine(string body, string message)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			script.ExecutionLimits.StringBudget = 50000;
			AssertTerminates(script, "coroutine.resume(coroutine.create(function() " + body + " end)) return 'survived'", message);
		}

		[Test]
		public void Reset_ClearsTheStringAndEntryCounters()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.StringBudget = 1000;
			script.ExecutionLimits.TableEntryBudget = 100;
			const string code = "local t = {} for i = 1, 60 do t[i] = i end return #string.rep('x', 600)";

			Assert.AreEqual(600.0, script.DoString(code).Number);
			Assert.Throws<ScriptTerminationException>(() => script.DoString(code));

			script.ExecutionLimits.Reset();
			Assert.AreEqual(600.0, script.DoString(code).Number);

			AssertTerminates(script, "return string.rep('x', 600)", "string budget exceeded");
			script.ExecutionLimits.Reset();
			Assert.AreEqual(600.0, script.DoString(code).Number);
		}
	}
}
