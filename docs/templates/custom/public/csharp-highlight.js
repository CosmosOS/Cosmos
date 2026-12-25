// highlight.js reads C# word by word: it knows the keywords, the strings, the
// numbers, the comments and the name a declaration gives, and nothing about
// what an identifier is. A listing that calls an API, which is what the
// articles show, comes out in the colour of the text around a few keywords:
// VfsManager, FatFileSystemType and TryMount all look like local variables.
//
// The theme hands its highlight.js to configureHljs before it colours a page.
// This module takes that chance to add to the C# grammar the cases a reader
// can tell from the text alone, without knowing the program:
//
//   - a name that starts with a capital and is followed by another name, by a
//     dot, or sits after new, is, as, typeof or catch, is a type;
//   - a name followed by an opening parenthesis is a method;
//   - a name after a dot is a member, left in the colour of the text.
//
// It is a guess from the shape of the code, not what a compiler knows: a
// property used as the receiver of a call (Device.Flush()) is coloured as a
// type. The colours are in main.css, under "C# listings".

// The type arguments a generic name carries, one level of nesting deep.
const GENERIC_ARGS = '(?:<[^<>;(){}=&|]*(?:<[^<>;(){}=&|]*>[^<>;(){}=&|]*)*>)?';

// The words that can follow a value and are not the name of a variable:
// "Count is 0" declares nothing.
const NOT_A_NAME = '(?!(?:is|as|in|and|or|not|when|switch|with)\\b)';

// What follows a type in a declaration: its type arguments, a ? or [] suffix,
// then the name being declared.
const DECLARES = `(?=${GENERIC_ARGS}\\??(?:\\[[\\s,]*\\])*\\??\\s+${NOT_A_NAME}[A-Za-z_@])`;

// What follows the name of a method being called.
const CALLS = `(?=${GENERIC_ARGS}\\s*\\()`;

const QUALIFIER = /(?:global::)?(?:[A-Za-z_]\w*\.)*/;
const TYPE_NAME = /[A-Z]\w*/;

function csharpModes(language) {
    // using System.IO; and using Sys = Cosmos.Kernel.System; name namespaces,
    // which stay in the colour of the text. A using statement or declaration
    // (using FileStream file = ...) is not matched and goes on to the rules
    // below.
    const usingDirective = {
        match: /\busing\s+(?:static\s+)?(?:[A-Za-z_]\w*\s*=\s*)?[A-Za-z_][\w.]*\s*;/,
        keywords: ['using', 'static'],
        relevance: 0,
    };

    // new FatFormatOptions { ... }, new Iso9660FileSystemType(cdrom). It has
    // to come before the grammar's own rule for new, which would leave the
    // name to the method rule.
    const created = {
        match: [/\bnew/, /\s+/, QUALIFIER, TYPE_NAME],
        scope: { 4: 'type' },
        relevance: 0,
    };

    // public MemoryBlockDevice(string name, ...): modifiers and no return
    // type make a constructor, which carries the name of its type. The
    // grammar would follow it as a method.
    const constructed = {
        match: [/\b(?:(?:public|private|protected|internal|static|unsafe|extern)\s+)+/, /[A-Z]\w*(?=\s*\()/],
        scope: { 2: 'type' },
        relevance: 0,
    };

    // public static implicit operator Address4(uint value): the type a
    // conversion gives.
    const converted = {
        match: [/\boperator/, /\s+/, QUALIFIER, /[A-Z]\w*(?=\s*\()/],
        scope: { 4: 'type' },
        relevance: 0,
    };

    // device is IRemovableMedia { ... }, x as Stream. A name with a dot after
    // it is left to the rules below: key is ConsoleKey.Escape tests a value
    // of the type, not the type.
    const tested = {
        match: [/\b(?:is|as)/, /\s+/, /(?:not\s+)?/, /[A-Z]\w*\b(?!\s*\.)/],
        scope: { 4: 'type' },
        relevance: 0,
    };

    // where T : class: the type parameter a constraint is about.
    const constrained = {
        match: [/\bwhere/, /\s+/, /[A-Z]\w*(?=\s*:)/],
        scope: { 3: 'type' },
        relevance: 0,
    };

    // typeof(Kernel), default(VfsStat), catch (IOException).
    const named = {
        match: [/\b(?:typeof|sizeof|default|catch)/, /\s*\(\s*/, QUALIFIER, TYPE_NAME],
        scope: { 4: 'type' },
        relevance: 0,
    };

    // .TryMount(...), .Count, and .PartitionLocation where = ... for a type
    // nested in another. A member that is neither called nor declares
    // something keeps the colour of the text, and is taken here so that the
    // rules for types never see it.
    const member = {
        relevance: 0,
        variants: [
            { match: [/\.\s*/, new RegExp(`[A-Za-z_]\\w*${CALLS}`)], scope: { 2: 'title.function' } },
            { match: [/\.\s*/, new RegExp(`[A-Z]\\w*${DECLARES}`)], scope: { 2: 'type' } },
            { match: /\.\s*[A-Za-z_]\w*/ },
        ],
    };

    // List<Partition>, IReadOnlyList<VfsMount>: the names between the angle
    // brackets. A comparison (a < b) is not taken: the bracket has to open a
    // list of names that closes.
    const typeArguments = {
        begin: /<(?=[\w\s,.?[\]]*(?:<[\w\s,.?[\]]*>[\w\s,.?[\]]*)*>)/,
        end: />/,
        keywords: language.keywords,
        relevance: 0,
        contains: [{ match: /\b[A-Z]\w*/, scope: 'type', relevance: 0 }, 'self'],
    };

    // System.IO.File, Cosmos.Kernel.System.Network.EndPoint and anything
    // after global:: start with a namespace, which is not a type: its first
    // name is taken here, in the colour of the text, before the rule for a
    // name followed by a dot sees it.
    const namespaceRoot = {
        match: /\b(?:global::[A-Za-z_]\w*|(?:System|Cosmos|Microsoft)(?=\s*\.))/,
        keywords: ['global'],
        relevance: 0,
    };

    // FatFileSystemType fat, VfsMount? mount, Span<byte> data: a type, then
    // the name it declares. And Console.WriteLine, MountFlags.None: a type,
    // then one of its static members.
    const declaring = { match: new RegExp(`\\b[A-Z]\\w*${DECLARES}`), scope: 'type', relevance: 0 };
    const accessed = { match: /\b[A-Z]\w*(?=\s*\.\s*[A-Za-z_])/, scope: 'type', relevance: 0 };

    // ReadThrows<IOException>(path): a method called without a receiver.
    const called = { match: new RegExp(`\\b[A-Z]\\w*${CALLS}`), scope: 'title.function', relevance: 0 };

    return { usingDirective, created, constructed, converted, tested, constrained, named, member, typeArguments, namespaceRoot, declaring, accessed, called };
}

// The grammar the theme ships, with the rules above added. Every lookup of a
// mode of that grammar is allowed to find nothing: a later highlight.js that
// arranges its C# grammar differently then loses a refinement, not the page.
function extendCsharp(language) {
    const modes = csharpModes(language);
    const { usingDirective, created, constructed, converted, tested, constrained, named, member, typeArguments, namespaceRoot, declaring, accessed, called } = modes;
    const expression = [converted, tested, constrained, named, member, typeArguments, namespaceRoot, declaring, accessed, called];

    const root = language.contains;
    const ownNew = root.findIndex(mode => typeof mode.beginKeywords === 'string' && mode.beginKeywords.split(' ').includes('new'));
    const functionMode = root.find(mode => mode.className === 'function' || mode.scope === 'function');
    const classMode = root.find(mode => mode.beginKeywords === 'class interface');
    const namespaceMode = root.find(mode => mode.beginKeywords === 'namespace');

    // A declaration the grammar already follows (public static bool
    // TryMount(string name, Partition partition, ...)) is a mode of its own:
    // the types of its return value and of its parameters are found there.
    if (functionMode && Array.isArray(functionMode.contains)) {
        const parameters = functionMode.contains.find(mode => mode.className === 'params' || mode.scope === 'params');
        if (parameters && Array.isArray(parameters.contains)) {
            // [NotNullWhen(true)] out VfsMount? mount: an attribute on a
            // parameter, in the colour the grammar gives one on its own line.
            parameters.contains.push({
                scope: 'meta',
                begin: /\[(?=[A-Z]\w*\s*[\](,])/,
                end: /\]/,
                excludeBegin: true,
                excludeEnd: true,
                relevance: 0,
                contains: [{ scope: 'string', begin: /"/, end: /"/ }],
            }, created, ...expression);
        }
        functionMode.contains.push(converted, tested, constrained, typeArguments, namespaceRoot, declaring, accessed);

        // Span<T> As<T>(): the grammar looks for the method's name with a
        // pattern whose type arguments can run from the first bracket of the
        // line to the last, and takes Span for the name. The type arguments
        // are held to one closed list, which leaves Span to the rule for a
        // type that declares.
        const titled = functionMode.contains.find(mode => mode && mode.returnBegin && typeof mode.begin === 'string'
            && mode.begin.endsWith('\\(') && Array.isArray(mode.contains));
        if (titled) {
            titled.begin = `[a-zA-Z_]\\w*\\s*${GENERIC_ARGS}\\s*\\(`;
        }

        // T Access<T>(): the grammar gives a method's type parameters the
        // scope of the method's own name. They are types.
        for (const mode of functionMode.contains) {
            for (const child of (mode && Array.isArray(mode.contains) ? mode.contains : [])) {
                if (child && child.begin === '<' && Array.isArray(child.contains)) {
                    child.contains = child.contains.map(
                        name => (name && name.scope === 'title' ? { ...name, scope: 'type' } : name));
                }
            }
        }
    }

    // struct and enum declarations name a type as class and interface do.
    // The type an enum is stored in (enum MountFlags : uint) is a keyword,
    // and is matched first so that it is not taken for a type's name.
    if (classMode && Array.isArray(classMode.contains)) {
        const builtIn = (language.keywords && language.keywords.built_in) || [];
        const stored = { match: new RegExp(`\\b(?:${builtIn.join('|') || 'int'})\\b`), scope: 'built_in', relevance: 0 };
        root.push({ ...classMode, beginKeywords: 'struct enum', contains: [stored, ...classMode.contains] });
    }

    // namespace Cosmos.Kernel.System; is a namespace like the one a using
    // directive names: the colour of the text, not the colour of a type.
    if (namespaceMode && Array.isArray(namespaceMode.contains)) {
        namespaceMode.contains = namespaceMode.contains.map(
            mode => (mode && mode.scope === 'title' ? { begin: mode.begin, relevance: 0 } : mode));
    }

    root.splice(ownNew < 0 ? root.length : ownNew, 0, created, constructed);
    root.push(usingDirective, ...expression);
    return language;
}

// The theme calls this with its highlight.js before it colours the page.
export function configureCsharpHighlight(hljs) {
    const shipped = hljs.getLanguage('csharp');
    if (!shipped || typeof shipped.rawDefinition !== 'function') {
        return;
    }
    const aliases = shipped.aliases;
    hljs.registerLanguage('csharp', () => {
        const language = shipped.rawDefinition();
        try {
            extendCsharp(language);
        } catch {
            return shipped.rawDefinition();
        }
        return language;
    });
    if (aliases) {
        hljs.registerAliases(aliases, { languageName: 'csharp' });
    }
}
