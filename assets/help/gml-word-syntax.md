Mew Mew supports additional word-based syntax in GML. These forms are normalized before compilation.

| --- | --- |
| and | && |
| or | \|\| |
| xor | ^^ |
| not | ! |
| mod | % |
| div | Integer division |
| is | == |
| isnot / is not | != |
| then | Optional condition separator |
| and then | && with the following OR expression grouped |

```gml
if (ready and not finished) then
{
    finished = true;
}
```

Use `is` to compare two values, not to assign one.

```gml-compare
Pre-compile
if (state is 1 and target isnot noone)
{
    state = 2;
}
---
Post-compile
if (state == 1 && target != noone)
{
    state = 2;
}
```

## and then

```gml-compare
Pre-compile
if (ready and then jump or start)
{
    begin_game();
}
---
Post-compile
if (ready && (jump || start))
{
    begin_game();
}
```
