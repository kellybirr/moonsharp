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
			AssertTerminates(script, "load('x x', string.rep('x', 999))", "string length limit exceeded"); // its error message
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

		// Each builds a new string from a long one of the host's.
		[TestCase("return string.reverse(long)")]
		[TestCase("return string.upper(long)")]
		[TestCase("return string.lower(long)")]
		[TestCase("return string.sub(long, 2)")]
		[TestCase("return string.match(long, '.+')")]
		[TestCase("return string.find(long, '(.+)')")]
		[TestCase("for w in string.gmatch(long, '.+') do end")]
		[TestCase("string.gsub(long, '.+', function() return '' end)")]
		[TestCase("pcall(string.upper, long)")]
		[TestCase("return json.parse('{ \"k\": \"' .. 'v\" }', false), json.parse(doc, false)")]
		[TestCase("return json.parse(keydoc, false)")]
		public void MaxStringLength_CoversStringsBuiltFromHostStrings(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			script.Globals["long"] = new string('x', 5000);
			script.Globals["doc"] = "{ \"k\": \"" + new string('x', 5000) + "\" }";
			script.Globals["keydoc"] = "{ \"" + new string('x', 5000) + "\": 1 }";
			AssertTerminates(script, code, "string length limit exceeded (1000 characters)");
		}

		[Test]
		public void MaxStringLength_AllowsShortStringsFromLongHostStrings()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			script.Globals["long"] = new string('x', 5000);
			script.Globals["host"] = (System.Func<string>)(() => new string('x', 5000));
			script.Globals["doc"] = "[" + string.Join(",", Enumerable.Repeat("\"xxxxxxxxxx\"", 500)) + "]";
			DynValue res = script.DoString(@"
				assert(#string.sub(long, 2, 1001) == 1000)
				assert(#string.match(long, string.rep('x', 1000)) == 1000)
				assert(string.find(long, 'xx') == 1)
				assert(#json.parse(doc, false) == 500)
				return #host()");
			Assert.AreEqual(5000.0, res.Number);
		}

		[Test]
		public void MaxStringLength_MeasuresAJoinedErrorMessageExactly()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxStringLength = 1000;
			const string code = "local a = string.rep('x', {0}) local _, m = xpcall(function() error('e') end, function() return a, {1} end) return #m";
			Assert.AreEqual(1000.0, script.DoString(string.Format(code, 999, "''")).Number);
			Assert.AreEqual(1000.0, script.DoString(string.Format(code, 993, "123456")).Number);
			AssertTerminates(script, string.Format(code, 994, "123456"), "string length limit exceeded");
		}

		[TestCase("pcall(42)")]
		[TestCase("xpcall(42, error)")]
		public void StringLimits_CoverCallingANonFunction(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.StringBudget = 0;
			AssertTerminates(script, code, "string budget exceeded");

			script.ExecutionLimits.StringBudget = null;
			script.ExecutionLimits.MaxStringLength = 5;
			AssertTerminates(script, code, "string length limit exceeded");
		}

		// A chunk is bytecode the VM trusts: its header and its instructions both name sizes to allocate.
		[TestCase("load(chunk)")]
		[TestCase("loadsafe(chunk)")]
		[TestCase("load((function() local c = chunk return function() local r = c c = nil return r end end)())")]
		public void MemoryCaps_RefuseBinaryChunksFromScripts(string code)
		{
			string chunk = new Script().DoString("return string.dump(function() return 42 end)").String;

			System.Action<ExecutionLimits>[] caps =
			{
				l => l.MaxStringLength = 100000, l => l.StringBudget = 100000, l => l.TableEntryBudget = 100000
			};

			foreach (System.Action<ExecutionLimits> cap in caps)
			{
				Script script = new Script();
				script.Globals["chunk"] = chunk;
				cap(script.ExecutionLimits);
				DynValue res = script.DoString("return " + code);
				Assert.IsTrue(res.Tuple[0].IsNil());
				StringAssert.Contains("binary chunk", res.Tuple[1].String);

				// The host may still load one.
				Assert.AreEqual(42.0, script.DoString(chunk).Number);
			}

			Script unlimited = new Script();
			unlimited.Globals["chunk"] = chunk;
			Assert.AreEqual(42.0, unlimited.DoString("return " + code + "()").Number);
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
		[TestCase("for i = 1, 100 do xpcall(function() error(s) end, function(m) t[i] = m return '' end) end")]
		[TestCase("for i = 1, 100 do string.gsub(s, '.+', function(c) t[i] = c return '' end) end")]
		[TestCase("for i = 1, 100 do string.gsub(s, '((.+))', function(c, d) t[i] = d return '' end) end")]
		[TestCase("local e = dynamic.prepare('#(s .. s)') for i = 1, 100 do t[i] = dynamic.eval(e) end")]
		[TestCase("local e = dynamic.prepare('${ s .. 1 } == nil') for i = 1, 100 do t[i] = dynamic.eval(e) end")]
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

		[TestCase("dynamic.eval('s .. s')", 2000)]
		[TestCase("dynamic.eval('${ s .. s }')", 2000)]
		[TestCase("dynamic.eval('${ [s .. s] = 1 }')", 2000)]
		[TestCase("dynamic.eval('s')", 0)]
		[TestCase("dynamic.eval('${ s, s }')", 0)]
		[TestCase("string.match(s, '.+')", 1000)]
		[TestCase("string.find(s, '(.+)')", 1000)]
		[TestCase("string.gsub(s, '.+', function() return '' end)", 1000)]
		[TestCase("string.gsub(s, '()x', function() return '' end)", 0)]
		[TestCase("json.parse(doc, false)", 1009)]
		public void StringBudget_ChargesExactly(string code, int characters)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["s"] = new string('x', 1000);
			script.Globals["doc"] = "{ \"k\":\"" + new string('x', 1000) + "\"}";

			script.ExecutionLimits.StringBudget = characters;
			script.DoString(code);

			if (characters > 0)
			{
				script.ExecutionLimits.Reset();
				script.ExecutionLimits.StringBudget = characters - 1;
				AssertTerminates(script, code, "string budget exceeded");
			}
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
		[TestCase("return json.parse('[ ' .. string.rep('[ ], ', 600) .. ']', false)")]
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

		private class FixedLoader : Loaders.ScriptLoaderBase
		{
			private readonly System.Func<object> m_Load;

			public FixedLoader(System.Func<object> load)
			{
				m_Load = load;
				ModulePaths = new string[] { "?" };
			}

			public override object LoadFile(string file, Table globalContext) { return m_Load(); }
			public override bool ScriptFileExists(string name) { return true; }
		}

		[TestCase("loadfile('a')")]
		[TestCase("loadfilesafe('a')")]
		[TestCase("dofile('a')")]
		[TestCase("require('m' .. i)")]
		public void TableEntryBudget_CountsCodeLoadedFromFiles(string code)
		{
			const string source = "return 1";
			byte[] bytes = System.Text.Encoding.UTF8.GetBytes(source);
			System.Func<object>[] loads = { () => source, () => bytes, () => new System.IO.MemoryStream(bytes) };

			foreach (System.Func<object> load in loads)
			{
				Script script = new Script(CoreModules.Preset_Default);
				script.Options.ScriptLoader = new FixedLoader(load);
				script.ExecutionLimits.TableEntryBudget = 500;

				// What the host loads itself is free.
				for (int i = 0; i < 100; i++)
					script.LoadFile("a");

				AssertTerminates(script, "for i = 1, 100 do " + code + " end", "table entry budget exceeded (500 entries)");
			}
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

		// Rows as a host hands them over, read before any budget is set. About 1,200,000 characters.
		private static Script ScriptWithRows()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.DoString(@"
				rows = {}
				for r = 1, 2000 do
					local row = {}
					for c = 1, 40 do row['column_' .. c] = 'v' .. r end
					rows[r] = row
				end
				list = {}
				for i = 1, 100 do list[i] = string.rep('x', 1000) end");
			return script;
		}

		[TestCase("for _, row in ipairs(rows) do for k, v in pairs(row) do n = n + 1 end end")]
		[TestCase("for _, row in ipairs(rows) do local k, v = next(row) while k do n = n + 1 k, v = next(row, k) end end")]
		[TestCase("for row in rows do for v in row do n = n + 1 end end")]
		public void StringBudget_ReadingRowsIsFree(string pass)
		{
			Script script = ScriptWithRows();
			script.ExecutionLimits.StringBudget = 64 * 1024 * 1024 / 10; // a tenth of a real budget, for a tenth of the rows
			Assert.AreEqual(20 * 2000 * 40.0, script.DoString("local n = 0 for i = 1, 20 do " + pass + " end return n").Number);
		}

		[TestCase("for _, s in ipairs(list) do end")]
		[TestCase("for s in list do end")]
		[TestCase("select(2, table.unpack(list))")]
		[TestCase("unpack(list)")]
		[TestCase("table.insert(list, (table.remove(list)))")]
		[TestCase("rawget(list, 1)")]
		[TestCase("assert(list[1], list[2])")]
		[TestCase("pcall(function(...) return ... end, table.unpack(list))")]
		[TestCase("pcall(rawget, list, 1)")]
		[TestCase("xpcall(function(...) return ... end, error, table.unpack(list))")]
		[TestCase("coroutine.resume(coroutine.create(function() return table.unpack(list) end))")]
		[TestCase("local c = coroutine.wrap(function() coroutine.yield(table.unpack(list)) end) c()")]
		[TestCase("getmetatable(setmetatable({}, { __metatable = list[1] }))")]
		[TestCase("tostring(setmetatable({}, { __tostring = function() return list[1] end }))")]
		public void StringBudget_HandingBackStringsIsFree(string code)
		{
			Script script = ScriptWithRows();
			script.ExecutionLimits.StringBudget = 10000;
			script.DoString("for i = 1, 200 do " + code + " end");
		}

		// Every one of these reaches a function that builds a string through one that is free.
		[TestCase("pcall(string.rep, 'x', 100)")]
		[TestCase("pcall(pcall, string.rep, 'x', 100)")]
		[TestCase("xpcall(string.rep, error, 'x', 100)")]
		[TestCase("pcall(tostring, 12345678901)")]
		[TestCase("pcall(string.rep)")]
		[TestCase("xpcall(string.rep, string.upper)")]
		[TestCase("pcall(json.parse, long, false)")]
		[TestCase("xpcall(function() error('e') end, function(m) return m end)")]
		[TestCase("coroutine.resume(coroutine.create(function() json.parse(long, false) end))")]
		[TestCase("assert(string.rep('x', 100))")]
		[TestCase("select(1, string.rep('x', 100))")]
		[TestCase("table.unpack({ string.rep('x', 100) })")]
		[TestCase("tostring(setmetatable({}, { __tostring = function() return string.rep('x', 100) end }))")]
		[TestCase("pairs(setmetatable({}, { __pairs = function() return string.rep('x', 100) end }))")]
		[TestCase("rawget({ string.rep('x', 100) }, 1)")]
		[TestCase("string.gsub('x', 'x', function() return string.rep('x', 100) end)")]
		[TestCase("for k in setmetatable({}, { __iterator = function() return next, { string.rep('x', 100) } end }) do end")]
		public void StringBudget_CountsStringsBuiltBehindAFreeFunction(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["long"] = "{ " + new string('a', 100) + " }";
			script.ExecutionLimits.StringBudget = 10000;
			AssertTerminates(script, "for i = 1, 1000 do " + code + " end", "string budget exceeded (10000 characters)");
		}

		[Test]
		public void StringBudget_CountsWhatAHostFunctionReturns()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["host"] = (System.Func<string>)(() => new string('x', 100));
			script.ExecutionLimits.StringBudget = 10000;
			AssertTerminates(script, "for i = 1, 1000 do host() end", "string budget exceeded");
		}

		[Test]
		public void StringBudget_CountsWhatIsPrinted()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			long printed = 0;
			script.Options.DebugPrint = s => printed += s.Length;
			script.ExecutionLimits.StringBudget = 10000;
			AssertTerminates(script, "local s = string.rep('x', 100) while true do print(s, s) end", "string budget exceeded (10000 characters)");
			Assert.AreEqual(49 * 201, printed);
		}

		[Test]
		public void TableEntryBudget_CountsMatchIterators()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.TableEntryBudget = 1900;
			AssertTerminates(script, "local t = {} for i = 1, 1000 do t[i % 5] = string.gmatch('a', 'a') end", "table entry budget exceeded (1900 entries)");
		}

		// A host can hand over a string value that holds null. It reads as an empty one.
		[TestCase("return table.concat({ 'a', null, 'b' })", "ab")]
		[TestCase("return table.concat({ 'a', null, 'b' }, ',')", "a,,b")]
		[TestCase("return table.concat({ 'a', 'b' }, null)", "ab")]
		[TestCase("return (string.gsub('abc', 'b', { b = null }))", "ac")]
		[TestCase("return (string.gsub('abc', 'b', function() return null end))", "ac")]
		[TestCase("print('a', null, 'b') return printed", "a\t\tb")]
		[TestCase("print(setmetatable({}, { __tostring = function() return null end })) return printed", "")]
		public void NullStrings_ReadAsEmpty(string code, string expected)
		{
			foreach (bool capped in new bool[] { false, true })
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);
				script.Globals["null"] = DynValue.NewString((string)null);
				script.Options.DebugPrint = s => script.Globals["printed"] = s;

				if (capped)
				{
					script.ExecutionLimits.MaxStringLength = 1000;
					script.ExecutionLimits.StringBudget = 1000;
				}

				Assert.AreEqual(expected, script.DoString(code).String, code);
			}
		}

		// The deepest nesting the host allows in the tests below.
		private const int NESTING = 16;

		private static Script NestingScript()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox | CoreModules.LoadMethods);
			script.Options.DebugPrint = s => { };
			script.ExecutionLimits.MaxCallbackDepth = NESTING;
			return script;
		}

		// Without the limit, every one of these ends the process with a stack overflow.
		[TestCase("xpcall(function() error('a') end, function() error('b') end)")]
		[TestCase("local function f() string.gsub('x', 'x', f) end f()")]
		[TestCase("local function f() pcall(string.gsub, 'x', 'x', f) end f()")]
		[TestCase("local function f() table.sort({ 2, 1 }, f) end f()")]
		[TestCase("local t = setmetatable({}, {}) getmetatable(t).__lt = function() table.sort({ t, t }) end table.sort({ t, t })")]
		[TestCase("local t = setmetatable({}, {}) getmetatable(t).__tostring = function() print(t) return 'x' end print(t)")]
		[TestCase("local t = setmetatable({}, {}) getmetatable(t).__len = function() return table.concat(t) end table.concat(t)")]
		[TestCase("local function f() for k in setmetatable({}, { __iterator = f }) do end end f()")]
		[TestCase("local function f() load(f) end f()")]
		[TestCase("local function f() coroutine.wrap(f)() end f()")]
		[TestCase("local function f() coroutine.resume(coroutine.create(f)) end f()")]
		[TestCase("local function f() coroutine.wrap(function() string.gsub('x', 'x', f) end)() end f()")]
		[TestCase("local t = {} for i = 1, 5000 do t[i] = pcall end pcall(table.unpack(t))")]
		[TestCase("local t = {} for i = 1, 5000 do t[i] = xpcall end xpcall(table.unpack(t))")]
		public void MaxCallbackDepth_StopsEndlessNesting(string code)
		{
			AssertTerminates(NestingScript(), code, "callback nesting limit exceeded (16 levels)");
		}

		// Each level holds a string or a list that no budget has counted yet.
		[TestCase("local s = string.rep('x', 1000000) local function f() return (string.gsub(s, 'x$', f)) end f()")]
		[TestCase("local s = string.rep('x', 1000000) local t = setmetatable({}, {}) getmetatable(t).__tostring = function() print(s, t) return 'x' end print(t)")]
		[TestCase("local t = {} for i = 1, 100000 do t[i] = i end local function f() table.sort(t, f) end f()")]
		public void MaxCallbackDepth_BoundsWhatNestedCallbacksHold(string code)
		{
			Script script = NestingScript();
			script.ExecutionLimits.StringBudget = 64 * 1024 * 1024;
			script.ExecutionLimits.TableEntryBudget = 2000000;
			AssertTerminates(script, code, "callback nesting limit exceeded (16 levels)");
		}

		private const string NESTED_GSUB = "local function f(n) if n > 0 then string.gsub('x', 'x', function() f(n - 1) end) end end ";
		private const string NESTED_RESUME = "local function f(n) if n > 0 then coroutine.wrap(f)(n - 1) end end ";

		[TestCase(NESTED_GSUB)]
		[TestCase(NESTED_RESUME)]
		public void MaxCallbackDepth_AllowsExactlyThatManyLevels(string nest)
		{
			NestingScript().DoString(nest + "f(16)");
			AssertTerminates(NestingScript(), nest + "f(17)", "callback nesting limit exceeded (16 levels)");
		}

		[TestCase("local function f(n) if n == 0 then return 'done' end local ok, v = pcall(f, n - 1) return v end return f(100)")]
		[TestCase("local function f(n) if n == 0 then return 'done' end local ok, v = xpcall(function() return f(n - 1) end, tostring) return v end return f(100)")]
		[TestCase("local function f(n) if n == 0 then return 'done' end return (f(n - 1)) end return f(5000)")]
		[TestCase("return (string.gsub('DONE', '%u', function(c) return string.lower(string.format('%s', string.rep(c, 1))) end))")]
		[TestCase("local t = { 'b-one', 'c-', 'a-d' } table.sort(t, function(a, b) return a:gsub('%w', string.upper) < b:gsub('%w', string.upper) end) return t[1]:gsub('a%-d', 'done')")]
		[TestCase("local c = {} for i = 1, 100 do c[i] = coroutine.wrap(function() coroutine.yield() return 'done' end) c[i]() end return c[100]()")]
		[TestCase("local mt = { __tostring = function(t) return t.s end } return tostring(setmetatable({ s = 'done' }, mt))")]
		public void MaxCallbackDepth_LeavesOrdinaryCodeAlone(string code)
		{
			Assert.AreEqual("done", NestingScript().DoString(code).ToScalar().String, code);
		}

		// A callback that ended by an error is no longer nested, whoever caught the error.
		[TestCase("local function g() pcall(string.gsub, 'x', 'x', function() error('e') end) end for i = 1, 100 do g() end")]
		[TestCase("for i = 1, 100 do pcall(function() string.gsub('x', 'x', function() string.gsub('x', 'x', function() error('e') end) end) end) end")]
		[TestCase("for i = 1, 100 do coroutine.resume(coroutine.create(function() error('e') end)) end")]
		[TestCase("for i = 1, 100 do xpcall(function() error('e') end, function(m) return m end) end")]
		[TestCase("for i = 1, 100 do local c = coroutine.create(function() coroutine.yield() end) coroutine.resume(c) coroutine.resume(c) coroutine.resume(c) end")]
		public void MaxCallbackDepth_ComesBackDownAfterAnError(string code)
		{
			NestingScript().DoString(code + " " + NESTED_GSUB + "f(16)");
		}

		[Test]
		public void MaxCallbackDepth_ComesBackDownAfterATermination()
		{
			Script script = NestingScript();
			AssertTerminates(script, NESTED_GSUB + "f(17)", "callback nesting limit exceeded");
			AssertTerminates(script, NESTED_RESUME + "f(17)", "callback nesting limit exceeded");
			script.DoString(NESTED_GSUB + "f(16)");
			script.DoString(NESTED_RESUME + "f(16)");
		}

		[Test]
		public void MaxCallbackDepth_IsUnlimitedByDefault()
		{
			new Script(CoreModules.Preset_SoftSandbox).DoString(NESTED_GSUB + "f(60)");
		}

		// Each pair is repeated around a 1. Without the parser's limit, these end the process.
		private static readonly string[][] s_Nesting = new string[][]
		{
			new string[] { "return ", "(", "1", ")" },
			new string[] { "return ", "{", "1", "}" },
			new string[] { "return ", "${", "1", "}" },
			new string[] { "return ", "{a={[1]=", "1", "}}" },
			new string[] { "return ", "- ", "1", "" },
			new string[] { "return ", "not ", "1", "" },
			new string[] { "return ", "|x| (", "1", ")" },
			new string[] { "return ", "function() return ", "1", " end" },
			new string[] { "", "local function f() ", "", " end" },
			new string[] { "", "do ", "", " end" },
			new string[] { "", "if a then ", "", " end" },
			new string[] { "", "if a then else ", "", " end" },
			new string[] { "", "while a do ", "", " end" },
			new string[] { "", "repeat ", "", " until a" },
			new string[] { "", "for i = 1, 2 do ", "", " end" },
			new string[] { "", "for i in a do ", "", " end" },
			new string[] { "f", "(f", "", ")" },
			new string[] { "f", "{f", "", "}" },
			new string[] { "return a", "[a", "", "]" },
			// a chain inside a chain: neither is over a limit by itself
			new string[] { "return ", string.Concat(Enumerable.Repeat("1 + ", 100)) + "(", "1", ")" },
			new string[] { "return ", "(", "1", ")" + string.Concat(Enumerable.Repeat(" .. 1", 100)) },
			new string[] { "f", string.Concat(Enumerable.Repeat(".a", 100)) + "(f", "", ")" },
		};

		private static readonly string[] s_Chains = new string[]
		{
			"1 + ", "1 - ", "1 * ", "1 / ", "1 % ", "1 ^ ", "1 .. ", "1 == ", "1 < ", "1 and ", "1 or ", "1 + 1 * ",
		};

		private static string Nest(string[] n, int levels)
		{
			return n[0] + string.Concat(Enumerable.Repeat(n[1], levels)) + n[2] + string.Concat(Enumerable.Repeat(n[3], levels));
		}

		private static void AssertTooDeep(string code)
		{
			const string message = "chunk has too many syntax levels";
			string what = code.Substring(0, System.Math.Min(60, code.Length));

			Script script = new Script(CoreModules.Preset_SoftSandbox | CoreModules.LoadMethods);
			SyntaxErrorException ex = Assert.Throws<SyntaxErrorException>(() => script.LoadString(code), what);
			StringAssert.Contains(message, ex.DecoratedMessage, what);
			Assert.Throws<SyntaxErrorException>(() => script.DoString(code), what);

			script.Globals["code"] = code;
			DynValue loaded = script.DoString("return load(code)");
			Assert.IsTrue(loaded.Tuple[0].IsNil(), what);
			StringAssert.Contains(message, loaded.Tuple[1].String, what);

			// a dynamic expression can't hold a function
			if (code.StartsWith("return ") && !code.Contains("function") && !code.Contains("|"))
			{
				script.Globals["code"] = code.Substring(7);
				StringAssert.Contains(message, script.DoString("return select(2, pcall(dynamic.eval, code))").String, what);
				StringAssert.Contains(message, script.DoString("return select(2, pcall(dynamic.prepare, code))").String, what);
			}
		}

		[Test]
		public void Parser_RefusesDeepNesting()
		{
			foreach (string[] n in s_Nesting)
			{
				AssertTooDeep(Nest(n, 201));
				AssertTooDeep(Nest(n, 50000));
			}
		}

		[Test]
		public void Parser_RefusesEndlessChains()
		{
			foreach (string term in s_Chains)
				AssertTooDeep("return " + string.Concat(Enumerable.Repeat(term, 50000)) + "1");

			AssertTooDeep("return -" + string.Concat(Enumerable.Repeat("1 ^ ", 50000)) + "1");
			AssertTooDeep("return a" + string.Concat(Enumerable.Repeat(".b", 50000)));
			AssertTooDeep("return a" + string.Concat(Enumerable.Repeat("[1]", 50000)));
			AssertTooDeep("a" + string.Concat(Enumerable.Repeat("()", 50000)));
			AssertTooDeep("a" + string.Concat(Enumerable.Repeat(":b()", 50000)));
		}

		[Test]
		public void Parser_AcceptsRealisticCode()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox | CoreModules.LoadMethods);

			for (int i = 0; i < 19; i++)
				script.LoadString(Nest(s_Nesting[i], 90)); // a function takes two levels

			foreach (string term in s_Chains)
				script.LoadString("return " + string.Concat(Enumerable.Repeat(term, 900)) + "1");

			Assert.AreEqual(1000.0, script.DoString("return " + string.Concat(Enumerable.Repeat("1 + ", 999)) + "1").Number);
			Assert.AreEqual(1000, script.DoString("return " + string.Concat(Enumerable.Repeat("1 .. ", 999)) + "1").String.Length);
			Assert.AreEqual(1000.0, script.DoString("return dynamic.eval('" + string.Concat(Enumerable.Repeat("1 + ", 999)) + "1')").Number);
			Assert.AreEqual(5.0, script.DoString("a = {} a.a = a a.v = 5 return a" + string.Concat(Enumerable.Repeat(".a", 900)) + ".v").Number);

			// Statements and list items side by side don't add up, however many there are.
			script.DoString(string.Concat(Enumerable.Repeat("do local x = { 1 + 2 + 3, (4) } end ", 5000)));
			script.DoString("local t = { " + string.Concat(Enumerable.Repeat("{ 1 + 2, 'a' .. 'b' }, ", 5000)) + " }");
			script.DoString("local a = 1 if a == 0 then " + string.Concat(Enumerable.Repeat("elseif a == 2 then ", 5000)) + " end");
		}

		[Test]
		public void Json_RefusesDeepNesting()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["nest"] = (System.Func<int, string>)(n => string.Concat(Enumerable.Repeat("[ ", n)) + string.Concat(Enumerable.Repeat(" ]", n)));

			foreach (string code in new string[]
			{
				"local t = {} t[1] = t return json.serialize(t)",
				"local t = {} t.a = t return json.serialize(t)",
				"local t = {} t[1] = t t[2] = t return json.serialize(t)",
				"local t = {} for i = 1, 200 do t = { t } end return json.serialize(t)",
				"return json.parse(nest(201), false)",
				"return json.parse(nest(50000), false)",
				"return json.parse(string.rep('{ \"a\": ', 50000), false)",
			})
			{
				DynValue res = script.DoString("return pcall(function() " + code + " end)");
				Assert.IsFalse(res.Tuple[0].Boolean, code);
				StringAssert.Contains("more than 200 levels deep", res.Tuple[1].String, code);
			}

			Assert.AreEqual(400.0, script.DoString("return #json.serialize({ json.parse(nest(199), false) })").Number);
		}

		[Test]
		public void CallMetamethod_LoopIsAnOrdinaryError()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			DynValue res = script.DoString("local t = {} setmetatable(t, { __call = t }) return pcall(function() t() end)");
			Assert.IsFalse(res.Tuple[0].Boolean);
			StringAssert.Contains("loop in call", res.Tuple[1].String);

			Assert.AreEqual(1.0, script.DoString(
				"local f = function() return 1 end for i = 1, 20 do f = setmetatable({}, { __call = f }) end return f()").Number);
		}

		// Each insert moves the whole list, but is only a few instructions.
		[Test]
		public void CancellationToken_StopsALoopOfSlowLibraryCalls()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.DoString("t = {} for i = 1, 600000 do t[i] = i end");
			script.ExecutionLimits.CancellationToken = new CancellationTokenSource(200).Token;

			ScriptTerminationException error = null;
			Thread thread = new Thread(() => error = Assert.Throws<ScriptTerminationException>(
				() => script.DoString("for i = 1, 1000 do table.insert(t, 1, 0) end")));
			thread.IsBackground = true;
			thread.Start();

			// The VM's own next look at the token comes about a hundred inserts later, which takes far longer.
			Assert.IsTrue(thread.Join(2500), "still running");
			Assert.AreEqual("execution canceled by host deadline", error.Message);
			StringAssert.IsMatch(@"^chunk_\d+:\(1,", error.DecoratedMessage);
		}

		// The next CLR call after the token is canceled doesn't run, however it is made.
		[TestCase("cancel() mark()")]
		[TestCase("cancel() pcall(mark)")]
		[TestCase("pcall(function() cancel() mark() end) mark()")]
		[TestCase("cancel() string.gsub('x', 'x', mark)")]
		[TestCase("string.gsub('xx', 'x', function() cancel() mark() end)")]
		[TestCase("table.sort({ 3, 2, 1 }, function(a, b) cancel() mark() return a < b end)")]
		[TestCase("cancel() return setmetatable({}, { __index = mark }).x")]
		[TestCase("cancel() return setmetatable({}, { __add = mark }) + 1")]
		[TestCase("cancel() for x in mark do end")]
		[TestCase("cancel() setmetatable({}, { __call = mark })()")]
		[TestCase("coroutine.wrap(function() cancel() mark() end)()")]
		[TestCase("coroutine.resume(coroutine.create(function() cancel() mark() end)) mark()")]
		[TestCase("xpcall(function() cancel() error('e') end, mark)")]
		[TestCase("pcall(function() cancel() local x = nil + 1 end) mark()")]
		[TestCase("xpcall(function() cancel() local x = nil + 1 end, mark)")]
		public void CancellationToken_IsCheckedBeforeEachClrCall(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			CancellationTokenSource cts = new CancellationTokenSource();
			script.ExecutionLimits.CancellationToken = cts.Token;

			bool marked = false;
			script.Globals["cancel"] = DynValue.NewCallback((ctx, args) => { cts.Cancel(); return DynValue.Nil; });
			script.Globals["mark"] = DynValue.NewCallback((ctx, args) => { marked = true; return DynValue.Nil; });

			ScriptTerminationException ex = Assert.Throws<ScriptTerminationException>(() => script.DoString(code), code);
			Assert.AreEqual("execution canceled by host deadline", ex.Message, code);
			StringAssert.IsMatch(@"^chunk_\d+:\(1,", ex.DecoratedMessage, code);
			Assert.IsFalse(marked, code);

			// and the Script works again with a new token
			script.ExecutionLimits.CancellationToken = new CancellationTokenSource().Token;
			Assert.AreEqual("3,1", script.DoString("local s, n = string.gsub('x', 'x', '3') return s .. ',' .. n").String, code);
		}

		// These used to loop forever inside one library call, where no budget or cancellation looks.
		[TestCase("getmetatable('').__pairs = pairs return string.gsub('x', 'x', pairs)")]
		[TestCase("getmetatable('').__pairs = ipairs getmetatable('').__ipairs = pairs return string.gsub('x', 'x', pairs)")]
		public void OwnMetamethod_CannotHangALibraryCall(string code)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.MaxCallbackDepth = NESTING;
			script.ExecutionLimits.InstructionBudget = 100000;
			CancellationTokenSource cts = new CancellationTokenSource(2000);
			script.ExecutionLimits.CancellationToken = cts.Token;

			System.Exception error = null;
			Thread thread = new Thread(() =>
			{
				try { script.DoString(code); }
				catch (System.Exception ex) { error = ex; }
			});
			thread.IsBackground = true; // if it hangs, it doesn't hold up the runner
			thread.Start();

			Assert.IsTrue(thread.Join(10000), "still running: " + code);
			Assert.IsInstanceOf<ScriptRuntimeException>(error);
			StringAssert.Contains("loop in call", error.Message);
		}

		[Test]
		public void ContextCall_FollowsCallMetamethodsUpToALimit()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.Globals["call"] = DynValue.NewCallback((ctx, args) => ctx.Call(args[0]));

			Assert.AreEqual(1.0, script.DoString(
				"local f = function() return 1 end for i = 1, 20 do f = setmetatable({}, { __call = f }) end return call(f)").Number);

			ScriptRuntimeException ex = Assert.Throws<ScriptRuntimeException>(
				() => script.DoString("local t = {} setmetatable(t, { __call = t }) call(t)"));
			StringAssert.Contains("loop in call", ex.Message);

			ex = Assert.Throws<ScriptRuntimeException>(() => script.DoString("call({})"));
			StringAssert.Contains("attempt to call a table value", ex.Message);
		}

		// The tail call a library function asks for may be to a script function.
		[Test]
		public void ContextCall_FollowsATailCallToAScriptFunction()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			Assert.AreEqual("xy", script.DoString(
				"getmetatable('').__pairs = function(s) return s .. 'y' end return (string.gsub('x', 'x', pairs))").String);
		}

		// No instruction runs and no callback nests here: without a step limit, these end the process.
		[TestCase("tostring(setmetatable({}, { __tostring = tostring }))")]
		[TestCase("pairs(setmetatable({}, { __pairs = pairs }))")]
		[TestCase("ipairs(setmetatable({}, { __ipairs = ipairs }))")]
		[TestCase("tostring(setmetatable({}, { __tostring = pairs, __pairs = tostring }))")]
		[TestCase("pairs(setmetatable({}, { __pairs = ipairs, __ipairs = tostring, __tostring = pairs }))")]
		[TestCase("local a, b = {}, {} setmetatable(a, { __call = b }) setmetatable(b, { __call = a }) a()")]
		[TestCase("local a, b = {}, {} setmetatable(a, { __pairs = b, __call = pairs }) setmetatable(b, { __pairs = a, __call = pairs }) pairs(a)")]
		[TestCase("getmetatable('').__pairs = pairs pairs('x')")]
		[TestCase("local t = setmetatable({}, { __pairs = pairs }) return pcall(pairs, t)")]
		[TestCase("local t = setmetatable({}, {}) getmetatable(t).__index = pairs getmetatable(t).__pairs = pairs return t.x")]
		[TestCase("local t = setmetatable({}, {}) getmetatable(t).__add = pairs getmetatable(t).__pairs = pairs return t + 1")]
		public void OwnMetamethod_LoopIsAnOrdinaryError(string code)
		{
			foreach (int? depth in new int?[] { null, NESTING })
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);
				script.ExecutionLimits.MaxCallbackDepth = depth;

				ScriptRuntimeException ex = Assert.Throws<ScriptRuntimeException>(() => script.DoString(code), code);
				StringAssert.Contains("loop in call", ex.DecoratedMessage, code);

				script = new Script(CoreModules.Preset_SoftSandbox);
				script.ExecutionLimits.MaxCallbackDepth = depth;
				DynValue res = script.DoString("return pcall(function() " + code + " end)");
				Assert.IsFalse(res.Tuple[0].Boolean, code);
				StringAssert.Contains("loop in call", res.Tuple[1].String, code);
			}
		}
	}
}
