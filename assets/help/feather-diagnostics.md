Feather reports errors, warnings, and suggestions in your GML, including GameMaker diagnostics and additional Mew Mew checks.

![](feather-diagnostics.png)

## Reviewing diagnostics

- Press Ctrl+Alt+M or click the Feather status button in the Code Editor to expand its problems.
- Open Mew Mew > Feather Diagnostics to choose Current GML, Current Object, or Entire Project.
- Filter by severity or search by rule code, message, or resource.
- Use Refresh to run the selected scan again.

The Mew Mew checks can report problems such as writing a function name as a statement without calling it, leaving an INI file open, unused local variables, and parameters whose references were not renamed.

## Settings

The Feather tab in Code Editor settings controls which diagnostics run, how they are displayed, and whether to delay syntax errors on the line you're currently typing.

Enable **Funny Feather** for comments that appear around mistakes in your code until you fix them. These are editor reactions, not comments added to your GML.

![](funny-feather.png)

See [Compiling](compiling) for GameMaker version compatibility.
