using System;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;

namespace MoonSharp.Interpreter.Tests.EndToEnd
{
	/// <summary>
	/// One pattern can keep a single library call busy for minutes, so the matcher counts its steps
	/// against the instruction budget and polls the cancellation token.
	/// </summary>
	[TestFixture]
	public class PatternLimitsTests
	{
		// Each of these takes minutes when nothing stops it.
		private static readonly string[] SLOW =
		{
			"string.find(string.rep('(', 150000), '%b()')",
			"string.match(string.rep('(', 150000), '%b()')",
			"string.gmatch(string.rep('(', 150000), '%b()')()",
			"string.gsub(string.rep('(', 150000), '%b()', '')",
			"string.find(string.rep('a', 100000), '[' .. string.rep('b', 100000) .. ']')",
			"string.find(string.rep('a', 100000), '%f[' .. string.rep('b', 100000) .. ']')",
			"string.find(string.rep('a', 300000), string.rep('a', 150000) .. 'b', 1, true)",
			"string.gsub(string.rep('a', 100000), '(b?)', string.rep('%1', 50000))",
			"string.find(string.rep('a', 300), string.rep('a*', 6) .. 'b')",
			"string.find(string.rep('a', 300), string.rep('.-', 6) .. 'b')",
			"string.find(string.rep('a', 60), string.rep('a?', 60) .. string.rep('a', 60) .. 'b')",
			"pcall(string.find, string.rep('(', 150000), '%b()')",
			"pcall(function() string.gsub('x', 'x', function() string.find(string.rep('(', 150000), '%b()') end) end)",
			"coroutine.wrap(function() string.find(string.rep('(', 150000), '%b()') end)()",
		};

		private static Exception RunWithTimeout(Script script, string code)
		{
			Exception error = null;
			Thread thread = new Thread(() =>
			{
				try { script.DoString(code); }
				catch (Exception ex) { error = ex; }
			});
			thread.IsBackground = true; // if it runs on, it doesn't hold up the runner
			thread.Start();

			Assert.IsTrue(thread.Join(15000), "still running: " + code);
			return error;
		}

		[Test]
		public void InstructionBudget_StopsTheMatcher()
		{
			foreach (string code in SLOW)
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);
				script.ExecutionLimits.InstructionBudget = 1000000;

				Exception error = RunWithTimeout(script, code);

				Assert.IsInstanceOf<ScriptTerminationException>(error, code);
				Assert.AreEqual("instruction budget exceeded (1000000 instructions)", error.Message, code);

				// it was noticed at once, and the Script still works
				Assert.Less(script.ExecutionLimits.Executed, 1000000 + 101000, code);
				script.ExecutionLimits.Reset();
				Assert.AreEqual(5050.0, script.DoString("local t = 0 for i = 1, 100 do t = t + i end return t").Number, code);
			}
		}

		[Test]
		public void CancellationToken_StopsTheMatcher()
		{
			foreach (string code in SLOW)
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);
				script.ExecutionLimits.CancellationToken = new CancellationTokenSource(100).Token;

				Exception error = RunWithTimeout(script, code);

				Assert.IsInstanceOf<ScriptTerminationException>(error, code);
				Assert.AreEqual("execution canceled by host deadline", error.Message, code);
			}
		}

		// The steps used to pass over the instruction at which the VM polls.
		[Test]
		public void CancellationToken_IsStillPolledBetweenShortMatches()
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			script.ExecutionLimits.CancellationToken = new CancellationTokenSource(100).Token;

			Exception error = RunWithTimeout(script, "while true do string.find('abcabcabd', '(%a)b[x-z]*d') string.gsub('aaa', 'a', 'b') end");
			Assert.IsInstanceOf<ScriptTerminationException>(error);
		}

		[TestCase("string.find('hello world', 'o w')", "5,7")]
		[TestCase("string.find('hello world', 'wor', 1, true)", "7,9")]
		[TestCase("string.find('aaab', 'aab', 1, true)", "2,4")]
		[TestCase("string.find('abc', 'abcd', 1, true)", "nil")]
		[TestCase("string.find('abc', '', 1, true)", "1,0")]
		[TestCase("string.find('abc', 'c', 4, true)", "nil")]
		[TestCase("string.find('abab', '(ab)%1')", "1,4,ab")]
		[TestCase("string.find('abac', '(ab)%1')", "nil")]
		[TestCase("string.find('x()', '()%1')", "nil")]
		[TestCase("string.match('f(a(b)c)d', '%b()')", "(a(b)c)")]
		[TestCase("string.match('THE (quick) fox', '%f[%a]%a+', 5)", "quick")]
		[TestCase("string.match('key = value', '^(%w+)%s*=%s*(%w+)$')", "key,value")]
		[TestCase("string.match('a-b]c', '[^%a]+')", "-")]
		[TestCase("string.match('x5y', '[0-9]')", "5")]
		[TestCase("string.gsub('hello world', '(%w+)', '<%1>')", "<hello> <world>,2")]
		[TestCase("string.gsub('abc', '', '-')", "-a-b-c-,4")]
		[TestCase("string.gsub('abc', '%w', '%0%0', 2)", "aabbc,2")]
		public void Matching_GivesTheSameResultsWithLimitsAndWithout(string code, string expected)
		{
			foreach (bool limited in new bool[] { false, true })
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);

				if (limited)
				{
					script.ExecutionLimits.InstructionBudget = 10000;
					script.ExecutionLimits.CancellationToken = new CancellationTokenSource().Token;
				}

				Assert.AreEqual(expected, script.DoString(
					"local r = { " + code + " } for i = 1, math.max(#r, 1) do r[i] = tostring(r[i]) end return table.concat(r, ',')").String, code);
			}
		}

		// Only levels that are open at the same time count toward the matcher's limit. A lazy or greedy
		// item that tries again and again stays at one level, however long the text.
		[TestCase("(a .. ',b'):match('^(.-),')", "100000")]
		[TestCase("(a .. ',b'):match('^.-,')", "100001")]
		[TestCase("(a .. ',b'):match('^(.-),(.-)$')", "100000,1")]
		[TestCase("(a .. 'b'):match('^a-b')", "100001")]
		[TestCase("('b' .. a):match('^(.*)b')", "0")]
		[TestCase("('b' .. a):match('^(.*)ba')", "0")]
		[TestCase("(a .. 'b'):match('a*b')", "100001")]
		[TestCase("(a .. 'b'):match('^(a+)b')", "100000")]
		[TestCase("(a .. 'b' .. a):match('^(a-)b%1$')", "100000")]
		[TestCase("(a .. '(' .. a .. ')b'):match('^.-(%b())b')", "100002")]
		[TestCase("(a .. '(' .. a .. ')b'):match('^.*(%b())b')", "100002")]
		[TestCase("(a .. ' FOX'):match('^.-%f[%u](%u+)')", "3")]
		[TestCase("(a .. ' FOX'):match('^.*%f[%u](%u+)')", "3")]
		[TestCase("(a .. 'x' .. a .. 'y'):match('^(.-)x(.-)y')", "100000,100000")]
		[TestCase("a:gsub('^(.-)$', '%1%1')", "200000,1")]
		[TestCase("(a .. ','):rep(2):gsub('(.-),', '<%1>')", "200004,2")]
		[TestCase("(a .. ','):rep(2):gmatch('(.-),')()", "100000")]
		public void LongText_Matches(string code, string expected)
		{
			foreach (bool limited in new bool[] { false, true })
			{
				Script script = new Script(CoreModules.Preset_SoftSandbox);

				if (limited)
					script.ExecutionLimits.InstructionBudget = 5000000;

				Assert.AreEqual(expected, script.DoString(
					"local a = string.rep('a', 100000) local r = { " + code + " } " +
					"for i = 1, #r do r[i] = type(r[i]) == 'string' and #r[i] or r[i] end return table.concat(r, ',')").String, code);
			}
		}

		// Each a? that matches holds its level open while the rest is tried. Standard Lua has the same limit.
		[TestCase(199, true)]
		[TestCase(200, false)]
		[TestCase(5000, false)]
		public void PatternThatRecurses_HasALimit(int items, bool matches)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			DynValue res = script.DoString("local n = " + items + " return pcall(string.match, string.rep('a', n), '^' .. string.rep('a?', n) .. '$')");

			Assert.AreEqual(matches, res.Tuple[0].Boolean);
			if (matches)
				Assert.AreEqual(items, res.Tuple[1].String.Length);
			else
				StringAssert.EndsWith("pattern too complex", res.Tuple[1].String);
		}

		// The matcher calls itself for each item, up to a fixed limit, whatever the pattern's length.
		[TestCase("string.rep('a?', 100000)", "pattern too complex")]
		[TestCase("string.rep('a*', 100000)", "pattern too complex")]
		[TestCase("string.rep('a-', 100000) .. 'b'", "pattern too complex")]
		[TestCase("string.rep('()', 100000)", "too many captures")]
		[TestCase("string.rep('(a', 100000)", "too many captures")]
		[TestCase("string.rep('.-a', 100000)", "pattern too complex")]
		[TestCase("string.rep('(a?)', 20) .. string.rep('a?a*a-', 100000)", "pattern too complex")]
		public void LongPattern_IsAnOrdinaryError(string pattern, string expected)
		{
			Script script = new Script(CoreModules.Preset_SoftSandbox);
			string message = null;
			Thread thread = new Thread(() =>
			{
				DynValue res = script.DoString("return pcall(string.find, string.rep('a', 100000), " + pattern + ")");
				message = res.Tuple[0].Boolean ? "no error" : res.Tuple[1].String;
			}, 1536 * 1024);
			thread.IsBackground = true;
			thread.Start();

			Assert.IsTrue(thread.Join(15000), pattern);
			StringAssert.EndsWith(expected, message, pattern);
		}
	}
}
