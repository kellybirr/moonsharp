# Coderz.MoonSharp.Plus

**A fork of [MoonSharp](http://www.moonsharp.org), created by Marco Mastropaolo.**
Fork maintained by Kelly Birr.

MoonSharp is a complete Lua interpreter written entirely in C#, and all the credit
for it belongs to Marco Mastropaolo and its contributors. This fork adds host-side
execution limits and two exact numeric types, aimed at embedding untrusted or
money-handling scripts. Everything the original library does, it still does; the
additions are strictly on top.

**Source and issues:** https://github.com/kellybirr/moonsharp

Ships a single `netstandard2.0` assembly with **no dependencies**, so it runs on
.NET 8/10, .NET Framework 4.6.1+, Mono and Unity without framework pinning.

---

## Execution limits — stopping runaway scripts

Stock MoonSharp gives a host no way to bound a script's execution: `while true do
end` hangs the calling thread, and a short loop can use up the process's memory.
This fork adds opt-in, per-`Script` limits on both.

```csharp
var script = new Script();
script.ExecutionLimits.InstructionBudget = 10_000_000;
script.ExecutionLimits.CancellationToken = cts.Token;
script.ExecutionLimits.MaxStringLength = 1_000_000;
script.ExecutionLimits.StringBudget = 50_000_000;
script.ExecutionLimits.TableEntryBudget = 1_000_000;
script.ExecutionLimits.MaxCallbackDepth = 16;

try
{
    script.DoString(untrustedSource);
}
catch (ScriptTerminationException ex)
{
    // limit reached or cancelled; ex.DecoratedMessage carries the source location
}
```

* `InstructionBudget` — max VM instructions for this `Script`; `null` = unlimited.
  Counting is cumulative until `ExecutionLimits.Reset()`. `Executed` reports the
  running count.
* `CancellationToken` — checked every 1024 instructions and before each CLR function the
  script calls, so a host can cancel on a wall-clock timeout.
* `MaxStringLength` — the longest string the script may build, in characters. It is
  checked while the string is built, before the memory is taken.
* `StringBudget` — total characters of every string the script builds, and of what it
  prints. A character takes 2 bytes. Reading strings that already exist is free.
* `TableEntryBudget` — total new table entries. Every new table and every new
  function counts as one too; overwriting an entry is free.
* `MaxCallbackDepth` — how many callbacks may be running inside one another: a
  `string.gsub` callback that calls `string.gsub` with a callback, and so on. See
  *Nesting* below.

All six are `null` or unset (unlimited) by default, and `Reset()` clears every
counter.

### Choosing the memory caps

Set all three: each one alone leaves a way around it. The budgets are cumulative.
They count what the script built, not what it still holds.

**An entry takes about 200 bytes** (measured on 64-bit .NET 10):

| 2,000,000 entries                 | Memory | Bytes per entry |
|-----------------------------------|--------|-----------------|
| number keys, number values        | 385 MB | 193 |
| new string keys, number values    | 465 MB | 232 |

A script that sets out to waste memory reaches about 360 bytes per entry, with many
tiny tables of mixed key types that hold the iterators `pairs` returns.

Other memory a script can hold counts as entries, at about its size:

* a list of more than 32 values in varargs, `table.unpack`, `string.byte` or
  `coroutine.yield`: one entry per 4 values
* the variables a function captures: one entry per 4
* a coroutine: 10,000 entries (its stacks take 2 MB)
* an iterator from `string.gmatch`: 2 entries, plus the characters of its string and
  pattern in the string budget
* source the script compiles, with `load`, `loadfile`, `dofile`, `require`, `dynamic.eval`
  or `dynamic.prepare`: one entry per character, plus 10. Files count by the byte if your
  script loader returns bytes or a stream

Four things to know:

* Library functions that only hand back existing strings are free: `next` (so `pairs`
  too), `ipairs`, `select`, `table.unpack`, `table.remove`, `rawget`, `assert`, `pcall`
  and the like. The strings any other CLR function returns are charged each time. That
  includes your own functions, even when the string already existed.
* Tables the host creates or fills for the script count while the budget is set. Call
  `Reset()` after preparing the script's input if it shouldn't.
* `MaxStringLength` applies to strings the script builds. It can still read a longer one
  the host supplies, or that one of your own functions returns.
* While any of the three caps is set, `load` refuses the output of `string.dump` and
  returns nil and a message. The interpreter trusts bytecode, and a few crafted characters of
  it can ask for any amount of memory. Your own code can still load it, and so can `loadfile`,
  `dofile` and `require`, so don't let a script choose what your script loader returns.

### Nesting

Each callback that runs inside another one takes stack from the calling thread, and .NET
ends the process when that runs out. `MaxCallbackDepth` stops the script first. It counts
the places where the library calls back into the script: `string.gsub`, `table.sort`,
`__tostring`, an `xpcall` handler that itself fails, `coroutine.resume` and `wrap`,
`load` with a function, and your own CLR functions that call one. Script functions calling
each other don't count, nor does `pcall` over one, however deep. It also limits how many
half-built strings and lists nested callbacks can hold, which no budget has counted yet.

16 is plenty for ordinary scripts. With a limit of 16, the worst case measured needs about
500 KB of stack; with none, a failing `xpcall` handler overflows 1.5 MB after about 90 levels.

These limits are fixed and always on, and raise ordinary errors:

* Source may nest 200 levels of blocks and expressions, as in standard Lua. One chain, such
  as `a .. b .. c` or `a.b.c`, may have about 2,000 terms, less the nesting around it.
  Past that: "chunk has too many syntax levels".
* `json.parse` and `json.serialize` take 200 levels, so a table that contains itself is an
  error.
* A pattern may recurse 200 levels, as in standard Lua: about one for each optional or
  repeated item or capture in it, however long the text. Past that: "pattern too complex".
* One call may be passed on 20 times, by `__call` or by a library function that hands over
  to a metamethod. So `__pairs = pairs` is an error: "loop in call".

### Behaviour

**Script code cannot intercept termination.** `ScriptTerminationException`
deliberately does not derive from `ScriptRuntimeException`, so `pcall`/`xpcall`
won't catch it, `coroutine.resume` rethrows it, and `debug.debug()` re-raises
rather than swallowing it — a sandboxed script can't wrap itself in `pcall` to
survive its own budget.

Limitations worth knowing:

* **Configure limits before calling in.** The loop snapshots whether instruction checking is
  enabled when execution begins, so installing a budget on an already-running,
  initially-unlimited execution takes effect on the *next* call. Cancelling an
  already-installed token mid-run does work.
* **The instruction budget and cancellation preempt Lua code and pattern matching.** Each
  step of `string.find`, `match`, `gmatch` and `gsub` counts as one instruction, so searching
  a million characters costs about a million. Nothing else is interrupted: not a blocking
  CLR callback of yours, nor one long library call, such as `table.sort` on a huge table.
  A canceled script stops before its next CLR call, so it overruns by one such call at most.
  The budget doesn't measure time: `table.insert(t, 1, x)` on a long list is slow and costs
  a few instructions. Set a token if time matters.
  If you expose such callbacks, have them observe the same `CancellationToken`.
* **The memory caps don't cover live call frames.** Recursion depth is bounded by the
  VM's fixed stacks, but 20,000 live calls with 100 locals each still take about 120 MB.
* **`MaxCallbackDepth` doesn't see recursion inside your own CLR code.** A CLR function that
  recurses without calling the script has to bound itself.

With no limits set, only the fixed limits under *Nesting* apply, and performance is unchanged.
Nothing then bounds how long a script runs, or how long one pattern backtracks: as in standard
Lua, a short pattern such as `a*a*a*a*b` can take hours on a few hundred characters. Set a
budget or a token to stop that.

---

## Exact numeric types

Standard Lua `number` is a binary double, so `0.1 + 0.2 ~= 0.3` and integers above
2^53 lose precision. This fork adds two exact types that fix that. Both are
userdata types, available in every `CoreModules` preset including the hard
sandbox, and neither ever lets a raw CLR exception escape into the host — every
error they raise is catchable from script with `pcall`.

### `decimal` — exact fixed-point (`System.Decimal`)

```lua
local price    = decimal('19.99')
local total    = price * decimal('5')          -- 99.95, exactly
local discount = total * decimal('0.05')
print(decimal.round(total - discount, 2))      -- 94.95
print(decimal('0.1') + decimal('0.2'))         -- 0.3 (exactly)
```

### `integer` — exact 64-bit integers (`System.Int64`)

```lua
local big = integer('9223372036854775807')     -- integer.max; exact, unlike a number
print(integer(7) / integer(2))                 -- 3   (truncating integer division)
print(integer.max + integer(1))                -- error: integer overflow in '+'
```

Arithmetic on both types is *checked*: overflow, division or modulo by zero, and
values with no exact representation raise a script error instead of silently
producing a wrong answer.

Mixed-type expressions widen toward the representation that preserves the value,
so no fractional part is ever silently lost:

| Expression           | Result    |
|----------------------|-----------|
| `integer op integer` | `integer` (checked) |
| `integer op number`  | `number` (plain Lua semantics) |
| `integer op decimal` | `decimal` (checked) |
| `decimal op number`  | `decimal` (checked) |
| `decimal op decimal` | `decimal` (checked) |

Both types also carry a `__concat` metamethod, so they join strings under `..`
like the plain numbers they represent, in either operand order — the integer
keeps its exact text and the decimal its full scale:

```lua
print("total: " .. decimal('19.99') .. " / " .. integer(42))   -- total: 19.99 / 42
```

From the host side these are `MoonSharp.Interpreter.IntegerType` and
`MoonSharp.Interpreter.DecimalType`, registered via `CoreModules.Integer` and
`CoreModules.Decimal`.

Full documentation of the numeric types:
https://github.com/kellybirr/moonsharp#extended-numeric-types-integer-and-decimal

---

## Usage

```csharp
double MoonSharpFactorial()
{
    string script = @"
        -- defines a factorial function
        function fact (n)
            if (n == 0) then
                return 1
            else
                return n*fact(n - 1)
            end
        end

        return fact(5)";

    DynValue res = Script.RunString(script);
    return res.Number;
}
```

## About MoonSharp

MoonSharp is a complete Lua solution written entirely in C#, created and
maintained by **Marco Mastropaolo** — http://www.moonsharp.org

Everything below is the original library's work, unchanged by this fork:

* 99% compatible with Lua 5.2 (weak tables being the only unsupported feature)
* Support for metalua style anonymous functions (lambda-style)
* **Debugger** support via Debug Adapter Protocol, e.g. Visual Studio Code
* Runs on Ahead-of-time platforms like iOS, and on IL2CPP converted code
* No external dependencies
* Easy and performant interop with CLR objects, with runtime code generation
  where supported — methods, extension methods, overloads, fields, properties
  and indexers
* Complete Lua standard library with very few exceptions, plus extensions
* Async method support
* Bytecode dump/load for obfuscation and quicker parsing at runtime
* Embedded JSON parser to convert between JSON and Lua tables
* Easy opt-out of standard library modules to sandbox what scripts can access
* Script errors surface as exceptions
* Coroutines, including invocation of coroutines as C# iterators
* REPL interpreter, plus facilities to implement your own in a few lines

For differences between MoonSharp and standard Lua, see
http://www.moonsharp.org/moonluadifferences.html

Tutorials and further documentation: http://www.moonsharp.org

## License

Released under a 3-clause BSD license.

Copyright (c) 2014-2016, Marco Mastropaolo
All rights reserved.

Parts of the string library are based on the KopiLua project
(https://github.com/NLua/KopiLua) — Copyright (c) 2012 LoDC.

Debugger icons are from the Eclipse project (https://www.eclipse.org/).

Fork modifications copyright (c) 2026 Kelly Birr, released under the same
3-clause BSD license.
