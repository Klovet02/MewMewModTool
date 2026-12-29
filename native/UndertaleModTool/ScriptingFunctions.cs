using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UndertaleModLib;
using UndertaleModLib.Scripting;
using UndertaleModLib.Util;
using System.Security.Cryptography;
using UndertaleModLib.Models;
using UndertaleModLib.Decompiler;
using Microsoft.CodeAnalysis.Scripting.Hosting;
using System.Reflection;
using Newtonsoft.Json;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using System.IO.Pipes;
using System.Threading.Tasks;

namespace UndertaleModTool
{
    // Adding misc. scripting functions here
    public partial class MainWindow : MewWindow, INotifyPropertyChanged, IScriptInterface
    {
        public bool RunUMTScript(string path)
        {
            // By Grossley
            if (!File.Exists(path))
            {
                ScriptError(path + " does not exist!");
                return false;
            }
            RunScript(path).GetAwaiter().GetResult();
            if (!ScriptExecutionSuccess)
                ScriptError("An error of type \"" + ScriptErrorType + "\" occurred. The error is:\n\n" + ScriptErrorMessage, ScriptErrorType);
            return ScriptExecutionSuccess;
        }
        public void InitializeScriptDialog()
        {
            if (scriptDialog == null)
            {
                scriptDialog = new LoaderDialog("Script in progress...", "Please wait...");
                scriptDialog.Owner = this;
                scriptDialog.PreventClose = true;
            }
        }
        public bool LintUMTScript(string path)
        {
            try
            {
                scriptSetupTask.GetAwaiter().GetResult();
                string[] errors = ScriptingUtil.CompileScriptErrors(File.ReadAllText(path),
                    scriptOptions.WithFilePath(path).WithFileEncoding(System.Text.Encoding.UTF8), typeof(IScriptInterface));
                if (errors.Length != 0)
                    return report_lint_failure(string.Join(Environment.NewLine, errors), "CompilationErrorException");
                ScriptExecutionSuccess = true;
                ScriptErrorMessage = "";
                ScriptErrorType = "";
                return true;
            }
            catch (Exception exc)
            {
                return report_lint_failure(exc.Message, exc.GetType().Name);
            }
        }

        private bool report_lint_failure(string message, string type)
        {
            ScriptExecutionSuccess = false;
            ScriptErrorMessage = message;
            ScriptErrorType = type;
            ScriptError(message, "Script compile error");
            return false;
        }
    }
}
