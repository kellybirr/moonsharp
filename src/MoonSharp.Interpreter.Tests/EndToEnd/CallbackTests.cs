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
	}
}
