# GML Syntax Colors

GML uses syntax highlighting to distinguish resources, functions, variables, constants and other elements.

## Color Reference

### Resource Red

References to resources that exist in the currently loaded game.

```gml
sprite_index = spr_kris_idle;
instance_create(x, y, obj_heropink);
snd_play(snd_jump);
```

### Function Orange

Built-in and user-defined functions.

```gml
instance_destroy();
scr_pinklarp();
i_ex(obj_heropink);
```

### Keyword Orange

Language keywords.

```gml
if (visible)
{
    var result = true;
    return result;
}
else
{
    return false;
}
```

### Literal Red

Numeric values, hexadecimal values and literal keywords.

```gml
hp = 100;
speed = 3.5;
color = $FFFFFF;
active = true;
target = undefined;
```

### Constant Red

Built-in constants and enum names and members.

```gml
image_blend = c_white;
target = noone;
state = TestState.Idle;
```

### Built-in Green

Variables provided by GameMaker itself.

```gml
sprite_index = spr_kris_idle;
image_speed = 0.5;
x += 4;
direction = 270;
```

### Comment Green

Text ignored by the compiler.

```gml
// This is a single-line comment.

/*
    This is a multiline comment.
*/
```

### Global Magenta

Global variable names accessed through the global scope.

```gml
global.flag[3000] = 1;
global.fronting = "maddie";
global.vocaloid = true;
```

### Local Cream

Local variables and function arguments.

```gml
function calculate_damage(arg0, arg1)
{
    var _damage = arg0 + arg1;
    return _damage;
}
```

### String Yellow

Text enclosed in quotation marks.

```gml
name = "Pink";
message = "Hello, world!";
```

### Identifier Lavender

Ordinary identifiers, including instance variables, struct members and function declaration names.

```gml
function test_colors()
{
    health = 100;
    character.name = "Pink";
    character.hp = health;
}
```

### Scope Red

Identifiers that explicitly refer to a particular scope.

```gml
global.flag[0] = 1;
self.health = 100;
other.health -= 10;
```

### Operator White

Assignment, arithmetic, comparison and logical operators.

```gml
health -= damage;
active = health > 0 && visible;
result = a + b * c;
```

### Rainbow Delimiters

Matching brackets and ternary operators are colored according to their nesting depth.

```gml
if (array_length(items[0]) > 0)
{
    result = active ? a : (visible ? b : c);
	
	if flag_get(2225) < -8
	{
		snd_play(snd_altroute)
	}
}
```

Rainbow Brackets and Rainbow Ternaries can be configured in Code Editor Settings.

### Gutter Blue

Line numbers displayed alongside the code.

## Contextual Coloring

### Legacy and Modern GML

In older GameMaker games, such as UNDERTALE, scripts are resources that can also be invoked as functions.

```gml
callback = caster_play;
caster_play();
script_execute(caster_play);
```

- Referencing `caster_play` uses Resource Red.
- Invoking `caster_play()` uses Function Orange.
- `script_execute` uses Function Orange, while its script argument uses Resource Red.

In modern GML games, such as DELTARUNE, recognized function identifiers can remain Function Orange even when referenced without parentheses.

### Local Variable Scope

The same identifier may receive different colors depending on where it is used.

```gml
function first()
{
    var counter = 0;
    counter++;
}

function second()
{
    counter++;
}
```

In `first`, `counter` is a local variable and uses Local Cream.

In `second`, `counter` is not declared locally and may use Identifier Lavender.

### Struct Members

A struct member does not become a local variable simply because it shares a local variable's name.

```gml
var hp = 100;

character.hp = hp;
```

The standalone `hp` uses Local Cream, while the struct member uses Identifier Lavender.

### Argument Aliases

```gml
function example(arg0, arg1)
{
    return arg0 + arg1;
}
```
Identifiers such as `arg0` and `arg1` may use Local Cream or Built-in Green, depending on your argument alias color preference.

### Macros and Enums

```gml
#macro MAX_HEALTH 100

enum TestState
{
    Idle,
    Moving,
    Attacking
}

health = MAX_HEALTH;
state = TestState.Idle;
```

Macros use Keyword Orange.

Enum names and members use Constant Red.

### Resources Inside Strings

```gml
sprite_index = spr_kris_idle;
sprite_index = asset_get_index("spr_kris_idle");
```

The first resource reference uses Resource Red. The second uses String Yellow because the resource name is supplied as a string.

## Troubleshooting

### My resource is Identifier Lavender!

```gml
instance_create(x, y, obj_new_character);
```

If you wrote code referencing a resource before importing or creating that resource, Mew Mew may not immediately recognize it.

Once the resource exists, press **Ctrl+Alt+Enter** to recompile the code and refresh its recognition. If the current entry is hooked in a GMLive playtest, stop the playtest first to use this shortcut for normal recompilation.

If the identifier remains lavender, verify that the resource exists and that its name is spelled correctly.

### My function isn't Function Orange!

```gml
scr_new_function();
```

The function may not have been compiled or registered yet. Its name may also be misspelled.

Verify that the function exists in the loaded game and recompile the relevant code.

### My local variable has an unexpected color!

```gml
var sprite_index = 10;
var obj_heropink = 20;
```

Recognized resource names and built-in variables take priority over ordinary local-variable coloring.

Avoid naming local variables after existing resources or built-in variables.

### My rainbow brackets lost their colors for a moment!

```gml
result = a ? b : (c ? d : e);
```

Mew Mew recalculates highlighting after relevant code changes. Colors may briefly disappear or change while this analysis is being updated.

### Is Identifier Lavender an error?

No. Identifier Lavender is a normal syntax color used for things like variables.

Syntax highlighting helps you understand code, but it does not determine whether that code is valid.

Similarly, correctly colored resources, functions and matching delimiters do not guarantee successful compilation.

Refer to compiler errors and Feather diagnostics for actual code problems.

;P
