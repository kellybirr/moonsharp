using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MoonSharp.Interpreter.Tree;

namespace MoonSharp.Interpreter.Serialization.Json
{
	/// <summary>
	/// Class performing conversions between Tables and Json.
	/// NOTE : the conversions are done respecting json syntax but using Lua constructs. This means mostly that:
	/// 1) Lua string escapes can be accepted while they are not technically valid JSON, and viceversa
	/// 2) Null values are represented using a static userdata of type JsonNull
	/// 3) Do not use it when input cannot be entirely trusted
	/// </summary>
	public static class JsonTableConverter
	{
		// Both directions recurse, and running out of thread stack ends the process.
		private const int MAX_LEVELS = 200;

		/// <summary>
		/// Converts a table to a json string
		/// </summary>
		/// <param name="table">The table.</param>
		/// <returns></returns>
		public static string TableToJson(this Table table)
		{
			StringBuilder sb = new StringBuilder();
			TableToJson(sb, table, null, 1);
			return sb.ToString();
		}

		/// <summary>
		/// Tables to json.
		/// </summary>
		/// <param name="sb">The sb.</param>
		/// <param name="table">The table.</param>
		/// <param name="limits">The string limits to apply, or null for none.</param>
		/// <param name="level">How deep the table is, from 1.</param>
		private static void TableToJson(StringBuilder sb, Table table, ExecutionLimits limits, int level)
		{
			if (level > MAX_LEVELS)
				throw new ScriptRuntimeException("cannot convert to json a table that contains itself or is nested more than {0} levels deep", MAX_LEVELS);

			bool first = true;

			if (table.Length == 0)
			{
				sb.Append("{");
				foreach (TablePair pair in table.Pairs)
				{
					if (pair.Key.Type == DataType.String && IsValueJsonCompatible(pair.Value))
					{
						if (!first)
							sb.Append(',');

						ValueToJson(sb, pair.Key, limits, level);
						sb.Append(':');
						ValueToJson(sb, pair.Value, limits, level);

						first = false;
					}
				}
				sb.Append("}");
			}
			else
			{
				sb.Append("[");
				for (int i = 1; i <= table.Length; i++)
				{
					DynValue value = table.Get(i);
					if (IsValueJsonCompatible(value))
					{
						if (!first)
							sb.Append(',');

						ValueToJson(sb, value, limits, level);

						first = false;
					}
				}
				sb.Append("]");
			}
		}

		/// <summary>
		/// Converts a generic object to JSON
		/// </summary>
		public static string ObjectToJson(object obj)
		{
			return ObjectToJson(obj, null);
		}

		/// <summary>
		/// Converts a generic object to JSON for a script, within its string limits. A small table that
		/// holds another one many times over can come out as a huge string.
		/// </summary>
		internal static string ObjectToJson(object obj, ExecutionLimits limits)
		{
			DynValue v = ObjectValueConverter.SerializeObjectToDynValue(null, obj, JsonNull.Create(), JsonEmptyArray.Create());
			StringBuilder sb = new StringBuilder();
			ValueToJson(sb, v, limits, 0);

			if (limits != null)
				limits.CheckStringLength(sb.Length); // the closing brackets

			return sb.ToString();
		}



		private static void ValueToJson(StringBuilder sb, DynValue value, ExecutionLimits limits, int level)
		{
			if (limits != null)
				limits.CheckStringLength((long)sb.Length + (value.Type == DataType.String && value.String != null ? value.String.Length : 0));

			switch (value.Type)
			{
				case DataType.Boolean:
					sb.Append(value.Boolean ? "true" : "false");
					break;
				case DataType.Number:
					sb.Append(value.Number.ToString("r"));
					break;
				case DataType.String:
					string escaped = EscapeString(value.String ?? "");
					if (limits != null)
						limits.CheckStringLength((long)sb.Length + escaped.Length);
					sb.Append(escaped);
					break;
				case DataType.Table:
					TableToJson(sb, value.Table, limits, level + 1);
					break;
				case DataType.UserData:
					sb.Append(JsonEmptyArray.IsJsonEmptyArray(value) ? "[]" : "null");
					break;
				case DataType.Nil:
				case DataType.Void:
				default:
					sb.Append("null");
					break;
			}
		}

		private static string EscapeString(string s)
		{
			s = s.Replace(@"\", @"\\");
			s = s.Replace(@"/", @"\/");
			s = s.Replace("\"", "\\\"");
			s = s.Replace("\f", @"\f");
			s = s.Replace("\b", @"\b");
			s = s.Replace("\n", @"\n");
			s = s.Replace("\r", @"\r");
			s = s.Replace("\t", @"\t");
			return "\"" + s + "\"";
		}

		private static bool IsValueJsonCompatible(DynValue value)
		{
			return value.Type == DataType.Boolean || value.IsNil() ||
				value.Type == DataType.Number || value.Type == DataType.String ||
				value.Type == DataType.Table ||
				JsonNull.IsJsonNull(value) ||
				JsonEmptyArray.IsJsonEmptyArray(value);
		}

		/// <summary>
		/// Converts a json string to a table
		/// </summary>
		/// <param name="json">The json.</param>
		/// <param name="script">The script to which the table is assigned (null for prime tables).</param>
		/// <param name="emptyArrays">Whether empty arrays should be parsed as JsonEmptyArray rather than a Table.</param>
		/// <returns>A table containing the representation of the given json.</returns>
		public static DynValue ParseString(string json, Script script = null, bool emptyArrays = false)
		{
			return ParseString(json, script, emptyArrays, null);
		}

		/// <summary>
		/// As the public overload, for a script. The limits apply to each string in the json, which the
		/// caller has charged as a whole. They are null for a host, whose strings may have any length.
		/// </summary>
		internal static DynValue ParseString(string json, Script script, bool emptyArrays, ExecutionLimits limits)
		{
			Lexer L = new Lexer(0, json, false);

			if (L.Current.Type == TokenType.Brk_Open_Curly)
				return ParseJsonObject(L, script, emptyArrays, 1, limits);
			else if (L.Current.Type == TokenType.Brk_Open_Square)
				return ParseJsonArray(L, script, emptyArrays, 1, limits);
			else
				throw new SyntaxErrorException(L.Current, "Unexpected token : '{0}'", L.Current.Text);
		}

		private static void AssertToken(Lexer L, TokenType type)
		{
			if (L.Current.Type != type)
				throw new SyntaxErrorException(L.Current, "Unexpected token : '{0}'", L.Current.Text);
		}

		private static void CheckLevel(Lexer L, int level)
		{
			if (level > MAX_LEVELS)
				throw new SyntaxErrorException(L.Current, "json is nested more than {0} levels deep", MAX_LEVELS);
		}

		private static string GetStringText(Lexer L, ExecutionLimits limits)
		{
			if (limits != null)
				limits.CheckMaxStringLength(L.Current.Text.Length);

			return L.Current.Text;
		}

		private static DynValue ParseJsonArray(Lexer L, Script script, bool emptyArray, int level, ExecutionLimits limits)
		{
			CheckLevel(L, level);

			Table t = new Table(script);

			L.Next();

			while (L.Current.Type != TokenType.Brk_Close_Square)
			{
				DynValue v = ParseJsonValue(L, script, emptyArray, level, limits);
				t.Append(v);
				L.Next();

				if (L.Current.Type == TokenType.Comma)
					L.Next();
			}

			return emptyArray && t.Length == 0 ? JsonEmptyArray.Create() : DynValue.NewTable(t);
		}

		private static DynValue ParseJsonObject(Lexer L, Script script, bool emptyArray, int level, ExecutionLimits limits)
		{
			CheckLevel(L, level);

			Table t = new Table(script);

			L.Next();

			while (L.Current.Type != TokenType.Brk_Close_Curly)
			{
				AssertToken(L, TokenType.String);
				string key = GetStringText(L, limits);
				L.Next();
				AssertToken(L, TokenType.Colon);
				L.Next();
				DynValue v = ParseJsonValue(L, script, emptyArray, level, limits);
				t.Set(key, v);
				L.Next();

				if (L.Current.Type == TokenType.Comma)
					L.Next();
			}

			return DynValue.NewTable(t);
		}

		private static DynValue ParseJsonValue(Lexer L, Script script, bool emptyArray, int level, ExecutionLimits limits)
		{
			if (L.Current.Type == TokenType.Brk_Open_Curly)
			{
				return ParseJsonObject(L, script, emptyArray, level + 1, limits);
			}
			else if (L.Current.Type == TokenType.Brk_Open_Square)
			{
				return ParseJsonArray(L, script, emptyArray, level + 1, limits);
			}
			else if (L.Current.Type == TokenType.String)
			{
				return DynValue.NewString(GetStringText(L, limits));
			}
			else if (L.Current.Type == TokenType.Number || L.Current.Type == TokenType.Op_MinusOrSub)
			{
				return ParseJsonNumberValue(L, script);
			}
			else if (L.Current.Type == TokenType.True)
			{
				return DynValue.True;
			}
			else if (L.Current.Type == TokenType.False)
			{
				return DynValue.False;
			}
			else if (L.Current.Type == TokenType.Name && L.Current.Text == "null")
			{
				return JsonNull.Create();
			}
			else
			{
				throw new SyntaxErrorException(L.Current, "Unexpected token : '{0}'", L.Current.Text);
			}
		}

		private static DynValue ParseJsonNumberValue(Lexer L, Script script)
		{
			bool negative;
			if (L.Current.Type == TokenType.Op_MinusOrSub)
			{
				// Negative number consists of 2 tokens.
				L.Next();
				negative = true;
			}
			else
			{
				negative = false;
			}
			if (L.Current.Type != TokenType.Number)
			{
				throw new SyntaxErrorException(L.Current, "Unexpected token : '{0}'", L.Current.Text);
			}
			var numberValue = L.Current.GetNumberValue();
			if (negative)
			{
				numberValue = -numberValue;
			}
			return DynValue.NewNumber(numberValue).AsReadOnly();
		}
	}
}
