using System;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
// arithmetic whatever the fuck it's from Aseprite
internal static class aseprite_math_thing
{
    private sealed class field_state
    {
        public bool is_float;
        public Action<object, string, object, object> on_applied;
        public object focus_target;
        public string focus_property;
        public object focus_value;
        public bool has_focus_value;
    }

    private static readonly ConditionalWeakTable<TextBox, field_state> installed = new();

    internal static void attach_int(TextBox box, Action<object, string, object, object> on_applied = null)
    {
        attach(box, false, on_applied);
    }

    internal static void attach_float(TextBox box, Action<object, string, object, object> on_applied = null)
    {
        attach(box, true, on_applied);
    }

    internal static bool eval_int(string source, out int result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(source) || source.Length > 160)
            return false;
        try
        {
            var parser = new expr_parser(source);
            decimal value = parser.read_sum();
            parser.skip_space();
            if (!parser.at_end || value != decimal.Truncate(value) ||
                value < int.MinValue || value > int.MaxValue)
                return false;
            result = (int)value;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or DivideByZeroException)
        {
            return false;
        }
    }

    internal static bool eval_float(string source, out float result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(source) || source.Length > 160)
            return false;
        try
        {
            var parser = new expr_parser(source);
            decimal value = parser.read_sum();
            parser.skip_space();
            if (!parser.at_end)
                return false;
            float converted = (float)value;
            if (!float.IsFinite(converted))
                return false;
            result = converted;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or DivideByZeroException)
        {
            return false;
        }
    }

    private static void attach(TextBox box, bool is_float, Action<object, string, object, object> on_applied)
    {
        if (box == null)
            return;
        if (installed.TryGetValue(box, out var existing))
        {
            existing.is_float = is_float;
            existing.on_applied = on_applied;
            if (!existing.has_focus_value)
                capture_focus(box, existing);
            return;
        }
        var state = new field_state { is_float = is_float, on_applied = on_applied };
        installed.Add(box, state);
        capture_focus(box, state);
        box.GotKeyboardFocus += (_, _) => capture_focus(box, state);
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            find(box, state);
            e.Handled = true;
        };
        box.PreviewLostKeyboardFocus += (_, _) =>
        {
            find(box, state);
            state.has_focus_value = false;
            state.focus_target = null;
            state.focus_property = null;
            state.focus_value = null;
        };
    }

    private static (object Target, PropertyInfo Property) find_target(BindingExpression binding)
    {
        if (binding?.ResolvedSource is not object target || string.IsNullOrEmpty(binding.ResolvedSourcePropertyName))
            return (null, null);
        PropertyInfo prop = target.GetType().GetProperty(binding.ResolvedSourcePropertyName,
            BindingFlags.Instance | BindingFlags.Public);
        return prop == null || !prop.CanRead ? (null, null) : (target, prop);
    }

    private static void capture_focus(TextBox box, field_state state)
    {
        var (target, prop) = find_target(box.GetBindingExpression(TextBox.TextProperty));
        if (target == null || prop == null)
        {
            state.has_focus_value = false;
            state.focus_target = null;
            state.focus_property = null;
            state.focus_value = null;
            return;
        }
        state.focus_target = target;
        state.focus_property = prop.Name;
        state.focus_value = prop.GetValue(target);
        state.has_focus_value = true;
    }

    private static void find(TextBox box, field_state state)
    {
        BindingExpression binding = box.GetBindingExpression(TextBox.TextProperty);
        var (target, prop) = find_target(binding);
        bool has_old = false;
        object old_value = null;
        if (target != null && prop != null)
        {
            if (state.has_focus_value && ReferenceEquals(target, state.focus_target) && prop.Name == state.focus_property)
                old_value = state.focus_value;
            else
                old_value = prop.GetValue(target);
            has_old = true;
        }

        bool applied = false;
        if (state.is_float)
        {
            if (eval_float(box.Text, out float fvalue))
            {
                box.Text = fvalue.ToString(CultureInfo.InvariantCulture);
                binding?.UpdateSource();
                applied = true;
            }
            else
            {
                binding?.UpdateTarget();
            }
        }
        else
        {
            if (eval_int(box.Text, out int value))
            {
                box.Text = value.ToString(CultureInfo.InvariantCulture);
                binding?.UpdateSource();
                applied = true;
            }
            else
            {
                binding?.UpdateTarget();
            }
        }

        if (applied && has_old && target != null && prop != null)
        {
            object new_value = prop.GetValue(target);
            if (!Equals(old_value, new_value))
            {
                state.focus_target = target;
                state.focus_property = prop.Name;
                state.focus_value = new_value;
                state.has_focus_value = true;
                state.on_applied?.Invoke(target, prop.Name, old_value, new_value);
            }
        }
    }

    private sealed class expr_parser
    {
        private readonly string source;
        private int position, nesting;

        internal expr_parser(string source) => this.source = source;
        internal bool at_end => position == source.Length;

        internal void skip_space()
        {
            while (position < source.Length && char.IsWhiteSpace(source[position]))
                position++;
        }

        private bool eat(char ch)
        {
            skip_space();
            if (position >= source.Length || source[position] != ch)
                return false;
            position++;
            return true;
        }

        internal decimal read_sum()
        {
            decimal value = read_product();
            while (true)
            {
                if (eat('+'))
                    value = checked(value + read_product());
                else if (eat('-'))
                    value = checked(value - read_product());
                else
                    return value;
            }
        }

        private decimal read_product()
        {
            decimal value = read_unary();
            while (true)
            {
                if (eat('*'))
                    value = checked(value * read_unary());
                else if (eat('/'))
                    value = checked(value / read_unary());
                else if (eat('%'))
                    value = checked(value % read_unary());
                else
                    return value;
            }
        }

        private decimal read_unary()
        {
            if (eat('+'))
                return read_unary();
            if (eat('-'))
                return checked(-read_unary());
            return read_power();
        }

        private decimal read_power()
        {
            decimal value = read_primary();
            if (eat('^'))
            {
                decimal exponent = read_unary();
                if (exponent != decimal.Truncate(exponent) || exponent < -64 || exponent > 64)
                    throw new FormatException("Exponent must be a small integer.");
                return power(value, (int)exponent);
            }
            return value;
        }

        private static decimal power(decimal value, int exponent)
        {
            int count = Math.Abs(exponent);
            decimal result = 1;
            while (count > 0)
            {
                result = checked(result * value);
                count--;
            }
            return exponent < 0 ? checked(1m / result) : result;
        }

        private decimal read_primary()
        {
            if (eat('('))
            {
                if (++nesting > 24)
                    throw new FormatException("Expression is too deeply nested.");
                try
                {
                    decimal value = read_sum();
                    if (!eat(')'))
                        throw new FormatException("Missing closing parenthesis.");
                    return value;
                }
                finally
                {
                    nesting--;
                }
            }
            return read_number();
        }

        private decimal read_number()
        {
            skip_space();
            int start = position;
            bool has_digit = false;
            while (position < source.Length && char.IsDigit(source[position]))
            {
                has_digit = true;
                position++;
            }
            if (position < source.Length && source[position] == '.')
            {
                position++;
                while (position < source.Length && char.IsDigit(source[position]))
                {
                    has_digit = true;
                    position++;
                }
            }
            if (!has_digit)
                throw new FormatException("Expected a number.");
            if (position < source.Length && (source[position] == 'e' || source[position] == 'E'))
            {
                position++;
                if (position < source.Length && (source[position] == '+' || source[position] == '-'))
                    position++;
                int exp_start = position;
                while (position < source.Length && char.IsDigit(source[position]))
                    position++;
                if (exp_start == position)
                    throw new FormatException("Invalid scientific notation.");
            }
            if (!decimal.TryParse(source.AsSpan(start, position - start),
                NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value))
                throw new FormatException("Invalid number.");
            return value;
        }
    }
}
