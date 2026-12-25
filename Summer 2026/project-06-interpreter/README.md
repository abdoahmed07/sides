# Lox Interpreter

An interpreter for the Lox programming language, built following
[Crafting Interpreters](https://craftinginterpreters.com) by Robert Nystrom.

- **`lox-java/`**: tree-walking interpreter (Part 2 of the book), complete
- **`lox-c/`**: bytecode virtual machine (Part 3), only started. So far it has the header files

## Running it

```bash
cd lox-java
./compile.sh                 # compile
java -cp out com.lox.Lox     # REPL
./compile.sh ../example.lox  # run a file
```

## Tests

```bash
cd lox-java
./test.sh
```

33 small programs run, and what they print is compared with the comments in them. 26 of them have a mistake on purpose, to check the message, the line number and the exit code.

## Example

```lox
// Closures work
fun makeCounter() {
    var count = 0;
    fun increment() {
        count = count + 1;
        return count;
    }
    return increment;
}

var c = makeCounter();
print c();  // 1
print c();  // 2

// Classes with inheritance
class Dog < Animal {
    speak() { print this.name + " barks."; }
}
```

See `example.lox` for a full demo of all features.

## Architecture

| File | Role |
|------|------|
| Scanner.java | Lexer: source text → tokens |
| Parser.java | Parser: tokens → AST |
| Resolver.java | Semantic analysis: variable scope, closures |
| Interpreter.java | Tree-walking evaluator |
| Environment.java | Scope chain for variable lookup |

## What I learned from this project

**The Visitor pattern finally made sense.** I'd seen it described in textbooks but never
understood why you'd want it. The interpreter uses it to add `interpret`, `print`, and
`resolve` operations to the AST without modifying the AST node classes. Once I built it, I
got it.

**Closures are surprisingly subtle.** The Java version stores the closing Environment in the
function object, which is conceptually clean but wastes memory. The book's C version uses
"upvalues": a smarter scheme where captured variables live on the stack until the closure
outlives the scope, then get moved to the heap.

## Custom extension — String Interpolation

I added f-string style interpolation, which isn't in the book:

```lox
var name = "world";
print f"Hello, {name}!";  // Hello, world!
```

Implementation: the scanner detects `f"..."` and splits it into text and `{...}` sections. It
passes the parser a chain of `+` between them, which already turns every value into text.
