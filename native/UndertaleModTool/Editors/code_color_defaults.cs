using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Windows.Interop;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using ImageMagick;


internal static class CodeColorDefaults
{
    public const string Rainbow1 = "#FFD75F";
    public const string Rainbow2 = "#FF6FD8";
    public const string Rainbow3 = "#5FD7FF";
    public const string Rainbow4 = "#AF87FF";
    public const string CurlyOnly = "#FFD75F";
    public const string Comment = "#5B995B";
    public const string String = "#FFFF00";
    public const string TemplateStringField = "#C0C0C0";
    public const string Identifier = "#B2B1FF";
    public const string GlobalVariable = "#F97BF9";
    public const string Function = "#B2B1FF";
    public const string InternalFunction = "#B2B1FF";
    public const string BuiltInVariable = "#58E35A";
    public const string Argument = "#FFF899";
    public const string Number = "#FF6464";
    public const string Keyword = "#F9B46F";
    public const string Constant = "#FF8080";
}
