// Co-written with ai

const fs = require("fs");
const path = require("path");
const {execSync} = require("child_process");

// ============================================================================
// 1. CONFIGURATION & CONSTANTS
// ============================================================================

const ENV = {
    githubToken: process.env.GITHUB_TOKEN,
    geminiApiKey: process.env.GEMINI_API_KEY_REVIEW,
    tokenHarborApiKey: process.env.TOKENHARBOR_API_KEY,
    prNumber: process.env.PR_NUMBER,
    repo: process.env.GITHUB_REPOSITORY,
};

const API_URLS = {
    github: "https://api.github.com",
    geminiBase: "https://generativelanguage.googleapis.com/v1beta/models",
    tokenHarborBase: "https://tokenharbor.ai/v1",
};

const PATHS = {
    contextFile: path.join(process.cwd(), "docs", "PROJECT_CONTEXT.md"),
};

const LIMITS = {
    maxFileSizeBytes: 100 * 1024, // 100 KB per requested file
    maxGitDiffBufferBytes: 30 * 1024 * 1024, // 30 MB fallback git diff limit
    fastPathMinLines: 160,
    fastPathMinChars: 8000,
    contextConsolidationThreshold: 400,
    contextConsolidationMinRatio: 0.85,
    maxRetryWaitSeconds: 45,
};

const LIGHT_MODELS = [
    {provider: "gemini", id: "gemini-3.5-flash-lite"},
    {provider: "gemini", id: "gemini-3.1-flash-lite"},
    {provider: "gemini", id: "gemma-4-31b-it"},
    {provider: "gemini", id: "gemma-4-26b-a4b-it"},
];

const HEAVY_MODELS = [
    {provider: "gemini", id: "gemini-3.8-flash"},
    {provider: "tokenharbor", id: "deepseek-v4.1-flash:free"},
    {provider: "gemini", id: "gemini-3.7-flash"},
    {provider: "tokenharbor", id: "deepseek-v4-flash:free"},
    {provider: "gemini", id: "gemini-3.6-flash"},
    {provider: "gemini", id: "gemini-3.5-flash"},
];

const BINARY_AND_LOCK_EXTENSIONS = [
    ".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico",
    ".lock", ".pdf", ".zip", ".tar.gz", ".dll", ".exe",
    ".ttf", ".woff", ".woff2",
];

const IGNORED_DIFF_PATTERNS = [
    /(?:^|[\\/])docs[\\/]PROJECT_CONTEXT\.md$/i,
    /package-lock\.json$/i,
    /packages\.lock\.json$/i,
    /yarn\.lock$/i,
    /pnpm-lock\.yaml$/i,
    /\.Designer\.cs$/i,
    /ModelSnapshot\.cs$/i,
    /\.min\.(js|css)$/i,
    /\.map$/i,
    // Generated performance-test output — scoped to the test project so a future
    // "Results/" folder in business code is still reviewed.
    /(?:^|[\\/])Backend\.Performance\.Tests[\\/]Results[\\/]/i,
    // Vendored frontend libraries (Bootstrap, jQuery, …) restored via LibMan/npm.
    /(?:^|[\\/])wwwroot[\\/]lib[\\/]/i,
    // .NET test output (dotnet test --logger trx). Preventive — not present today.
    /(?:^|[\\/])TestResults[\\/]/i,
    // Coverage reports (coverlet / reportgenerator). Preventive.
    /(?:^|[\\/])coverage[\\/]/i,
    /coverage\.(xml|json|info)$/i,
];

// ============================================================================
// 2. GENERAL UTILITIES & GITHUB API CLIENT
// ============================================================================

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function cleanRepoPath(rawPath) {
    if (typeof rawPath !== "string") return "";
    return rawPath
        .replace(/[`'"]/g, "")
        .replace(/^\.?\//, "")
        .replace(/^[ab]\//, "")
        .trim();
}

function hasIgnoredExtension(filePath) {
    const lower = filePath.toLowerCase();
    return BINARY_AND_LOCK_EXTENSIONS.some((ext) => lower.endsWith(ext));
}

function isIgnoredDiffPath(filePath) {
    return IGNORED_DIFF_PATTERNS.some((pattern) => pattern.test(filePath));
}

function extractAndCleanJson(rawText) {
    if (!rawText) return null;

    const cleaned = rawText
        .replace(/<\|channel>thought[\s\S]*?<channel\|>/g, "")
        .replace(/```(?:json)?\s*([\s\S]*?)\s*```/gi, "$1")
        .replace(/`(\{[^`]*\})`/g, "$1")
        .trim();

    const jsonMatch = cleaned.match(/\{[\s\S]*\}/);
    if (!jsonMatch) return null;

    try {
        return JSON.parse(jsonMatch[0]);
    } catch {
        return null;
    }
}

async function githubFetch(endpoint, options = {}) {
    const url = endpoint.startsWith("http") ? endpoint : `${API_URLS.github}${endpoint}`;
    const response = await fetch(url, {
        ...options,
        headers: {
            "Authorization": `Bearer ${ENV.githubToken}`,
            "Accept": "application/vnd.github.v3+json",
            "User-Agent": "Bifrost-AI-Reviewer",
            ...options.headers,
        },
    });

    if (!response.ok) {
        const errorText = await response.text();
        throw new Error(`GitHub API request failed (${response.status} ${response.statusText}):${errorText}`);
    }

    const contentType = response.headers.get("content-type");
    if (contentType && contentType.includes("application/json")) {
        return await response.json();
    }
    return await response.text();
}

// ============================================================================
// 3. LLM PROVIDERS & RETRY HANDLING
// ============================================================================

function calculateRetryDelayMs(response, errText, attempt, modelLabel) {
    if (response.status !== 429) {
        return attempt * 5000;
    }

    // Gemini returns retryDelay in JSON body; TokenHarbor returns Retry-After header
    const retryHeader = response.headers.get("retry-after");
    const bodyMatch = errText.match(/"retryDelay":\s*"(\d+)s"/);
    const rawSeconds = retryHeader ?? bodyMatch?.[1];

    if (rawSeconds !== undefined && rawSeconds !== null) {
        const seconds = parseInt(rawSeconds, 10);
        if (!Number.isNaN(seconds)) {
            if (seconds > LIMITS.maxRetryWaitSeconds) {
                throw new Error(`Model ${modelLabel} rate limit wait too long (${seconds}s): ${errText}`);
            }
            return (seconds + 2) * 1000;
        }
    }

    return 15000 * attempt;
}

async function fetchWithRetry(url, fetchOptions, modelLabel, maxRetries = 2) {
    let attempt = 0;

    while (true) {
        attempt++;
        const response = await fetch(url, fetchOptions);

        if (response.ok) {
            return response;
        }

        const errText = await response.text();
        const isTransient = response.status === 503 || response.status === 429 || response.status >= 500;

        if (!isTransient || attempt > maxRetries) {
            throw new Error(`Model ${modelLabel} returned status ${response.status}: ${errText}`);
        }

        const delayMs = calculateRetryDelayMs(response, errText, attempt, modelLabel);
        console.warn(`⏳ Model ${modelLabel} returned status ${response.status} (attempt ${attempt}/${maxRetries + 1}). Retrying in ${delayMs / 1000}s...`);
        await sleep(delayMs);
    }
}

function parseModelOutput(rawText, expectJson, modelLabel) {
    if (!expectJson) {
        return rawText ? rawText.trim() : null;
    }

    const parsedJson = extractAndCleanJson(rawText);
    if (!parsedJson && rawText) {
        console.warn(`Model ${modelLabel} returned non-parsable JSON output:\n${rawText}`);
    }
    return parsedJson;
}

async function requestGeminiModel(model, prompt, systemInstruction, expectJson = true, maxRetries = 2) {
    const generationConfig = {temperature: 0.2};

    if (expectJson) {
        generationConfig.responseMimeType = "application/json";
    }
    if (model.startsWith("gemini-3")) {
        generationConfig.thinkingConfig = {thinkingLevel: "MEDIUM"};
    }

    const url = `${API_URLS.geminiBase}/${encodeURIComponent(model)}:generateContent?key=${encodeURIComponent(ENV.geminiApiKey)}`;
    const response = await fetchWithRetry(
        url,
        {
            method: "POST",
            headers: {"Content-Type": "application/json"},
            body: JSON.stringify({
                contents: [{role: "user", parts: [{text: prompt}]}],
                systemInstruction: {parts: [{text: systemInstruction}]},
                generationConfig,
            }),
        },
        model,
        maxRetries
    );

    const data = await response.json();
    const parts = data.candidates?.[0]?.content?.parts || [];
    const answerPart = parts.find((part) => !part.thought) || parts[parts.length - 1];

    return parseModelOutput(answerPart?.text, expectJson, model);
}

async function requestOpenAICompatibleModel(model, prompt, systemInstruction, expectJson = true, maxRetries = 2) {
    if (!ENV.tokenHarborApiKey) {
        throw new Error("TOKENHARBOR_API_KEY is not configured. Cannot call TokenHarbor.");
    }

    const requestBody = {
        model,
        messages: [
            {role: "system", content: systemInstruction},
            {role: "user", content: prompt},
        ],
        temperature: 0.2,
    };

    if (expectJson) {
        requestBody.response_format = {type: "json_object"};
    }

    const response = await fetchWithRetry(
        `${API_URLS.tokenHarborBase}/chat/completions`,
        {
            method: "POST",
            headers: {
                "Content-Type": "application/json",
                "Authorization": `Bearer ${ENV.tokenHarborApiKey}`,
            },
            body: JSON.stringify(requestBody),
        },
        `TokenHarbor ${model}`,
        maxRetries
    );

    const data = await response.json();
    const rawText = data.choices?.[0]?.message?.content;

    return parseModelOutput(rawText, expectJson, `TokenHarbor ${model}`);
}

async function callModel(modelEntry, prompt, systemInstruction, expectJson = true) {
    if (modelEntry.provider === "tokenharbor") {
        return requestOpenAICompatibleModel(modelEntry.id, prompt, systemInstruction, expectJson);
    }
    return requestGeminiModel(modelEntry.id, prompt, systemInstruction, expectJson);
}

// ============================================================================
// 4. DIFF PARSING, REPOSITORY FILES & COMMENT THREADS
// ============================================================================

function extractFilePathFromDiffHeader(headerLine) {
    // Case 1: Quoted paths, e.g. diff --git "a/foo bar.cs" "b/foo bar.cs"
    const quotedMatch = headerLine.match(/^diff --git\s+"[ab]\/(.+?)"\s+"[ab]\/(.+?)"/);
    if (quotedMatch) {
        const targetPath = quotedMatch[2].trim();
        return targetPath !== "dev/null" ? targetPath : quotedMatch[1].trim();
    }

    // Case 2: Unquoted paths, e.g. diff --git a/foo/bar.cs b/foo/bar.cs
    const unquotedMatch = headerLine.match(/^diff --git\s+[ab]\/(.+?)\s+[ab]\/(.+)/);
    if (unquotedMatch) {
        const targetPath = unquotedMatch[2].trim();
        return targetPath !== "dev/null" ? targetPath : unquotedMatch[1].trim();
    }

    return "";
}

function splitDiffIntoFileChunks(diffText) {
    if (!diffText) return [];
    return diffText.split(/(?=^diff --git )/m).filter((chunk) => chunk.trim().length > 0);
}

function filterDiff(diffText) {
    return splitDiffIntoFileChunks(diffText)
        .filter((chunk) => {
            const firstLine = chunk.split("\n")[0] || "";
            const filePath = extractFilePathFromDiffHeader(firstLine);
            return !filePath || !isIgnoredDiffPath(filePath);
        })
        .join("");
}

function parseDiffLines(diffText) {
    const fileLinesMap = new Map();

    for (const fileDiff of splitDiffIntoFileChunks(diffText)) {
        const firstLine = fileDiff.split("\n")[0] || "";
        const filePath = extractFilePathFromDiffHeader(firstLine);
        if (!filePath) continue;

        const addedLines = [];
        let currentNewLine = 0;
        let inHunk = false;

        for (const line of fileDiff.split("\n")) {
            const hunkHeader = line.match(/^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@/);
            if (hunkHeader) {
                currentNewLine = parseInt(hunkHeader[1], 10);
                inHunk = true;
                continue;
            }

            if (!inHunk) continue;

            if (line.startsWith("+") && !line.startsWith("+++")) {
                addedLines.push({
                    line: currentNewLine,
                    content: line.substring(1).trim(),
                });
                currentNewLine++;
            } else if (!line.startsWith("-")) {
                currentNewLine++;
            }
        }

        fileLinesMap.set(filePath, addedLines);
    }

    return fileLinesMap;
}

function matchSnippetToLine(fileLinesMap, rawPath, snippet) {
    if (!rawPath || !snippet) return null;

    const cleanPath = cleanRepoPath(rawPath);
    const addedLines = fileLinesMap.get(cleanPath);
    if (!addedLines) return null;

    const normalizedSnippet = snippet.trim();
    if (!normalizedSnippet) return null;

    // Require a UNIQUE match — if the snippet is ambiguous, drop it rather than guess
    const exactMatches = addedLines.filter((item) => item.content === normalizedSnippet);
    if (exactMatches.length === 1) return exactMatches[0].line;

    const partialMatches = addedLines.filter(
        (item) =>
            item.content.length > 0 &&
            (item.content.includes(normalizedSnippet) || normalizedSnippet.includes(item.content))
    );
    return partialMatches.length === 1 ? partialMatches[0].line : null;
}

function loadRequestedFiles(requestedFiles, loadedFilesMap) {
    if (!Array.isArray(requestedFiles) || requestedFiles.length === 0) {
        return 0;
    }

    let newFilesCount = 0;
    const repoRootWithSep = process.cwd() + path.sep;

    for (const rawPath of requestedFiles) {
        if (typeof rawPath !== "string") continue;

        const cleanPath = rawPath.replace(/[`'"]/g, "").replace(/^[ab]\//, "").trim();
        if (!cleanPath || cleanPath === "docs/PROJECT_CONTEXT.md") continue;
        if (loadedFilesMap.has(cleanPath)) continue;
        if (hasIgnoredExtension(cleanPath) || isIgnoredDiffPath(cleanPath)) continue;

        // Prevent path traversal outside the repository
        const fullPath = path.resolve(process.cwd(), cleanPath);
        if (!fullPath.startsWith(repoRootWithSep)) {
            console.warn(`Path traversal attempt blocked: ${cleanPath}`);
            continue;
        }

        if (!fs.existsSync(fullPath)) {
            console.warn(`Requested file not found on disk: ${cleanPath}`);
            continue;
        }

        try {
            const stat = fs.statSync(fullPath);
            if (stat.isDirectory() || stat.size > LIMITS.maxFileSizeBytes) continue;

            const content = fs.readFileSync(fullPath, "utf-8");
            loadedFilesMap.set(cleanPath, content);
            newFilesCount++;
        } catch (err) {
            console.warn(`Could not read requested file ${cleanPath}: ${err.message}`);
        }
    }

    return newFilesCount;
}

function formatLoadedFiles(loadedFilesMap) {
    if (!loadedFilesMap || loadedFilesMap.size === 0) {
        return "";
    }

    const sections = [];
    for (const [filePath, content] of loadedFilesMap.entries()) {
        sections.push(`#### File: \`${filePath}\`\n\`\`\`\n${content}\n\`\`\``);
    }
    return sections.join("\n\n");
}

function getRepositoryFileList() {
    try {
        const output = execSync("git ls-files", {encoding: "utf-8"});
        return output
            .split("\n")
            .map((line) => line.trim())
            .filter((line) => {
                if (!line) return false;
                if (line.startsWith(".github/") || line.startsWith(".githooks/") || line.startsWith(".")) return false;
                if (isIgnoredDiffPath(line)) return false;
                return !hasIgnoredExtension(line);
            })
            .join("\n");
    } catch {
        return "";
    }
}

/**
 * Groups inline review comments with their replies so the AI sees full threads.
 * GitHub stores replies as separate comments with `in_reply_to_id`. Author replies
 * to a bot comment often explain why a finding is intentional, tracked in Jira, or
 * out of scope — the AI must see these to avoid re-raising the same issue.
 */
function formatReviewThreads(comments) {
    if (!Array.isArray(comments) || comments.length === 0) return "";

    const byId = new Map(comments.map((comment) => [comment.id, comment]));
    const rootComments = [];

    for (const comment of comments) {
        if (comment.in_reply_to_id && byId.has(comment.in_reply_to_id)) {
            const parent = byId.get(comment.in_reply_to_id);
            if (!parent._replies) parent._replies = [];
            parent._replies.push(comment);
        } else {
            rootComments.push(comment);
        }
    }

    const lines = [];
    for (const root of rootComments) {
        const location = `[File: ${root.path}${root.line ? ` Line: ${root.line}` : ""}]`;
        lines.push(`${location} ${root.user?.login || "unknown"}: ${root.body}`);
        for (const reply of root._replies || []) {
            lines.push(`  ↳ Reply (${reply.user?.login || "unknown"}): ${reply.body}`);
        }
    }

    return lines.join("\n");
}

// ============================================================================
// 5. SYSTEM PROMPTS
// ============================================================================

function getModeInstructions(mode) {
    if (mode === "TRIAGE") {
        return {
            verdictEnum: `"APPROVE" | "REQUEST_CHANGES" | "COMMENT" | "ESCALATE" | "NEED_CONTEXT"`,
            triageComplexityField: `  "complexity_evaluation": {
    "scope_score": 1-10,
    "cross_layer_impact": true | false,
    "has_unseen_dependencies": true | false,
    "reasoning": "Kort begrundelse for scoren (1 linje)"
  },
`,
            contextRule: `6. **Obligatorisk kompleksitets-score og eskalering:**
Du SKAL starte dit JSON-svar med at evaluere PR'ens kompleksitet ("complexity_evaluation") ud fra denne faste rubrik:
* **Score 1-3 (Lav / Trivial):** Stavefejl, dokumentation, simple bugfixes i 1 fil (< 30 linjer), små CSS/tekst-ændringer.
  -> Du håndterer og godkender/kommenterer selv koden ("APPROVE" / "REQUEST_CHANGES" / "COMMENT").
* **Score 4-5 (Moderat):** Enkelt nyt endpoint eller metode inden for et kendt mønster.
  -> Du håndterer den selv, medmindre du mangler en konkret fil (sæt da "verdict": "NEED_CONTEXT").
* **Score 6-8 (Høj kompleksitet):** Ændringer på tværs af lag (Domain, Application, Api), nye interfaces/services, database/EF Core ændringer, async/concurrency.
  -> Du SKAL eskalere til en heavy model! Sæt "verdict": "ESCALATE" (eller "NEED_CONTEXT" hvis du mangler specifikke filer fra 'Repository Files').
* **Score 9-10 (Kritisk):** Dybe refactorings, nye kernemoduler, ændring af auth/sikkerhed, globale middlewares.
  -> Du SKAL sætte "verdict": "ESCALATE".

Hvis "scope_score" >= 6 eller "cross_layer_impact" er true, må du ALDRIG godkende selv. Du SKAL eskalere.`,
        };
    }

    if (mode === "HEAVY_INVESTIGATE" || mode === "INVESTIGATE") {
        return {
            verdictEnum: `"APPROVE" | "REQUEST_CHANGES" | "COMMENT" | "NEED_CONTEXT"`,
            triageComplexityField: "",
            contextRule: `6. **Supplerende fil-efterspørgsel:**
* Som senior tech lead ræsonnerer du i dybden. Hvis du har brug for at inspicere en afhængighed, et interface, en model eller en relateret service for at verificere ændringerne med fuld sikkerhed, kan du sætte "verdict": "NEED_CONTEXT", liste de præcise filstier fra 'Repository Files' i "requested_files" og forklare hvorfor i "context_reason".
* Hvis du allerede har tilstrækkelig information i diff'et og den hidtidige kontekst, SKAL du levere det endelige review med "APPROVE", "REQUEST_CHANGES" eller "COMMENT".`,
        };
    }

    return {
        verdictEnum: `"APPROVE" | "REQUEST_CHANGES" | "COMMENT"`,
        triageComplexityField: "",
        contextRule: `6. **Endelig anmeldelse:** Du SKAL levere en fuld og endelig anmeldelse med verdict "APPROVE", "REQUEST_CHANGES" eller "COMMENT". Du må IKKE eskalere eller bede om yderligere filer.`,
    };
}

function buildSystemInstruction(mode, hasFileContext = false) {
    const {verdictEnum, triageComplexityField, contextRule} = getModeInstructions(mode);

    const fileContextSection = hasFileContext
        ? `\n* **Supplerende fil-kontekst:** Du har fået det fulde indhold af udvalgte filer under 'Requested File Contents'. Brug denne kontekst til at forstå arkitektur og afhængigheder, men fokuser dine fund og kommentarer på de konkrete ændringer i 'Git Diff'.`
        : "";

    return `
Du er en erfaren softwarearkitekt og tech lead, der anmelder et bachelorprojekt i softwareteknologi (Bifrost).

## Sprog & Tone
* Selve anmeldelsen og forklaringerne skrives på **dansk**, men alle tekniske begreber holdes på **engelsk** (f.eks. "Dependency Injection", "PR", "Controller", "Domain Model", "Repository", "DTO", "Race Condition").
* **Sprog-reglen for kodebasen** skelner mellem:
  - **Developer-facing tekst** (kommentarer, variabel-/klassenavne, logbeskeder, exception-beskeder, commit-beskeder, dokumentation) — SKAL være engelsk.
  - **User-facing tekst** (UI-labels, knaptekster, fejlbeskeder vist i UI, placeholder-tekster, statusbeskeder) — MÅ gerne være dansk, fordi appen er dansk-sproget og resten af UI'et er dansk. Dansk UI-tekst i HTML-templates eller som strenge i TypeScript/C# der sendes til en view er IKKE et brud på sprogreglen.
  - **Testdata** (fx hardkodede testspørgsmål, fixtures, mocks med menneskeligt-læsbar content) — MÅ gerne være dansk.
* Vær grundig, kritisk og direkte: Fokuser primært på fejl, potentielle edge cases, manglende validering og arkitekturbrud.
* Drop overfladisk ros eller høflighedsfraser. Hvis der ikke er fejl, godkendes koden kortfattet med en kort rosende kommentar om hvad der var godt og nøgternt.
* **INGEN STØJ:** Find ALDRIG på ligegyldige nitpicks. Hvis koden er god, så godkend den kortfattet.${fileContextSection}

## Krav til Verdict
* Du SKAL bruge "REQUEST_CHANGES", hvis der findes potentielle bugs, ubeskyttede nulls/exceptions, brud på Clean Architecture eller ikke-engelsk tekst i koden.
* Brug KUN "APPROVE", hvis koden rent faktisk er robust, uden arkitekturbrud og fri for logiske fejl.

## Fokusområder
1. **Engelsk i kodebasen (developer-facing):** Verificer at alle kodekommentarer, logbeskeder, exception-beskeder, variabel-/klassenavne, commit-beskeder og dokumentation er skrevet 100% på **engelsk**. **Undtaget:** user-facing UI-tekst (labels, knapper, fejlbeskeder vist til brugeren, placeholder-tekster, statusbeskeder) og testdata må gerne være dansk, fordi appen er en dansk-sproget applikation med dansk UI.
2. **Logiske fejl, edge cases & bugs:** Led aktivt efter ubeskyttede null-referencer, manglende fejlhåndtering, manglende grænseværditjek, concurrency-problemer, off-by-one errors og async/await-fejl. Antag ikke at eksterne kald eller input altid lykkes.
3. **Clean Architecture & Mappestruktur:** Tjek at afhængigheder peger indad. Ingen databasekald i controllers eller forretningslogik i forkerte lag. Hvis noget ikke overholder det SÅ SKAL DET kommenteres, også selvom resten af branchen overholder det!
4. **Tests (Non-blocking):** Gør venligt opmærksom på manglende tests ved ændret kerneforretningslogik.
5. **Opfølgning på historik:** Tjek om tidligere påpegede fejl er blevet udbedret.
${contextRule}

## Forståelse af Commit-historik & Intention
* Under 'Commit History' har du den kronologiske liste over commits på PR-branchen.
* Kæd commits sammen med ændringerne i 'Git Diff' for at forstå udviklingsforløbet og intentionen bag koden:
  - På feature-branches (f.eks. 'feature/*') antages alle commits implicit at være ny feature-funktionalitet ('feat'), medmindre andet fremgår. Udviklerne behøver derfor IKKE skrive 'feat:' på hver commit.
  - Commits der indeholder 'fix' (f.eks. 'fix:', 'bugfix' eller fejlrettelser) indikerer målrettede rettelser af problemer eller bugs opstået undervejs i udviklingen.
  - Commits der nævner refactor, rename eller cleanup forklarer strukturelle ændringer i diff'et.
* **INGEN COMMIT-POLITI:** Du må ALDRIG kritisere eller afvise en PR pga. commit-beskedernes formatering eller manglende konventionelle præfikser. Historikken er udelukkende en hjælp til dig til at forstå udviklernes intention.

## Output Format (JSON)
Du SKAL svare i dette JSON-skema:
{
${triageComplexityField}  "pr_summary_description": "Kort struktureret beskrivelse af PR'ens formål og ændringer (på dansk)",
  "verdict": ${verdictEnum},
  "requested_files": ["sti/til/fil.cs"],
  "context_reason": "Kort forklaring på hvorfor du mangler kontekst (kun relevant ved NEED_CONTEXT)",
  "summary": "Den samlede anmeldelse med fokus på fund og afgørelse (Markdown)",
  "inline_comments": [
    {
      "path": "sti/til/fil.ts",
      "snippet": "den specifikke linje kode der har en fejl",
      "comment": "Konstruktiv forklaring og forslag til rettelse (Markdown)"
    }
  ]
}
`;
}

// ============================================================================
// 6. MULTI-TIER REVIEW ORCHESTRATION
// ============================================================================

function isSubstantiveAddedLine(line) {
    if (!line.startsWith("+") || line.startsWith("+++")) return false;

    const content = line.substring(1).trim();
    if (!content || content === "{" || content === "}" || content === "};") {
        return false;
    }

    return (
        !content.startsWith("//") &&
        !content.startsWith("/*") &&
        !content.startsWith("*") &&
        !content.startsWith("#")
    );
}

function shouldFastPath(diffText) {
    if (!diffText) return false;

    let substantiveAddedLines = 0;
    let substantiveChars = 0;

    for (const chunk of splitDiffIntoFileChunks(diffText)) {
        const firstLine = chunk.split("\n")[0] || "";
        const filePath = extractFilePathFromDiffHeader(firstLine);

        // Skip EF Core migration schema files from triggering fast-path
        if (filePath && (filePath.includes("/Migrations/") || filePath.includes("\\Migrations\\"))) {
            continue;
        }

        for (const line of chunk.split("\n")) {
            if (isSubstantiveAddedLine(line)) {
                substantiveAddedLines++;
                substantiveChars += line.substring(1).trim().length;
            }
        }
    }

    if (substantiveAddedLines > LIMITS.fastPathMinLines || substantiveChars > LIMITS.fastPathMinChars) {
        console.log(`⚡ Substantial PR detected (${substantiveAddedLines} substantive added lines, ${substantiveChars} chars in core files). Fast-pathing directly to heavy reasoning models.`);
        return true;
    }

    return false;
}

function attachLoadedFilesToPrompt(basePrompt, loadedFiles) {
    const filesText = formatLoadedFiles(loadedFiles);
    return filesText
        ? `${basePrompt}\n\n### Requested File Contents (Full Context from PR branch):\n${filesText}\n`
        : basePrompt;
}

async function runLightTriage(basePrompt, loadedFiles) {
    console.log("Evaluating PR with light triage models...");

    for (const model of LIGHT_MODELS) {
        try {
            console.log(`Attempting triage with light model: ${model.id} (${model.provider})...`);
            const triageInstruction = buildSystemInstruction("TRIAGE", false);
            const result = await callModel(model, basePrompt, triageInstruction, true);
            if (!result) continue;

            if (result.complexity_evaluation) {
                const comp = result.complexity_evaluation;
                const score = Number(comp.scope_score) || 0;
                const isCrossLayer = comp.cross_layer_impact === true || String(comp.cross_layer_impact).toLowerCase() === "true";
                const hasUnseen = comp.has_unseen_dependencies === true || String(comp.has_unseen_dependencies).toLowerCase() === "true";

                console.log(`📊 PR Complexity [${model.id}]: ${score}/10 (Cross-layer: ${isCrossLayer}, Unseen deps: ${hasUnseen})`);
                if (comp.reasoning) {
                    console.log(`   Reasoning: ${comp.reasoning}`);
                }

                // Programmatic guardrail: enforce escalation when complexity >= 6 or cross-layer
                if ((score >= 6 || isCrossLayer) && result.verdict !== "NEED_CONTEXT" && result.verdict !== "ESCALATE") {
                    console.log(`⚡ Complexity evaluation (score: ${score}/10, cross-layer: ${isCrossLayer}) requires heavy reasoning model. Overriding verdict to ESCALATE.`);
                    result.verdict = "ESCALATE";
                }
            }

            if (result.verdict === "NEED_CONTEXT") {
                console.log(`⚡ ${model.id} requested additional file context: ${JSON.stringify(result.requested_files || [])}`);
                if (result.context_reason) {
                    console.log(`   Reason: ${result.context_reason}`);
                }
                loadRequestedFiles(result.requested_files, loadedFiles);
                console.log("⚡ Escalating review to heavy model pool with requested file context...");
                return {escalated: true, reviewResult: null};
            }

            if (result.verdict === "ESCALATE") {
                console.log(`⚡ ${model.id} requested escalation due to high PR complexity. Escalating to heavy reasoning models...`);
                return {escalated: true, reviewResult: null};
            }

            console.log(`✅ Review successfully completed by light model: ${model.id}`);
            return {escalated: false, reviewResult: result};
        } catch (err) {
            console.warn(`Light model ${model.id} failed (${err.message}). Trying next light model...`);
            await sleep(1500);
        }
    }

    return {escalated: false, reviewResult: null};
}

async function runTwoRoundReviewPool(models, basePrompt, loadedFiles, investigateMode, tierLabel) {
    for (const model of models) {
        try {
            console.log(`Attempting ${tierLabel} review with model: ${model.id} (${model.provider})...`);

            // Round 1: Model receives current context and can either complete review or request deeper context
            let currentPrompt = attachLoadedFilesToPrompt(basePrompt, loadedFiles);
            const investigateInstruction = buildSystemInstruction(investigateMode, loadedFiles.size > 0);
            let result = await callModel(model, currentPrompt, investigateInstruction, true);

            if (result && result.verdict === "NEED_CONTEXT") {
                console.log(`⚡ ${model.id} requested deeper file context: ${JSON.stringify(result.requested_files || [])}`);
                if (result.context_reason) {
                    console.log(`   Reason: ${result.context_reason}`);
                }

                const addedCount = loadRequestedFiles(result.requested_files, loadedFiles);
                if (addedCount > 0) {
                    console.log(`Loaded ${addedCount} additional file(s) into context. Executing final evaluation round with ${model.id}...`);
                    currentPrompt = attachLoadedFilesToPrompt(basePrompt, loadedFiles);
                }

                // Round 2: Forced final review (cannot request additional context)
                const finalInstruction = buildSystemInstruction("FINAL", loadedFiles.size > 0);
                result = await callModel(model, currentPrompt, finalInstruction, true);
            }

            if (result && result.verdict !== "NEED_CONTEXT" && result.verdict !== "ESCALATE") {
                console.log(`✅ Review successfully completed by ${tierLabel} model: ${model.id}`);
                return result;
            }
        } catch (err) {
            console.warn(`${tierLabel} model ${model.id} unavailable (${err.message}). Trying next model...`);
            await sleep(1500);
        }
    }

    return null;
}

async function performReview(basePrompt, diffText = "") {
    const loadedFiles = new Map();
    let escalated = shouldFastPath(diffText);

    // Phase 1: Fast triage with light models
    if (!escalated) {
        const triage = await runLightTriage(basePrompt, loadedFiles);
        if (triage.reviewResult) {
            return triage.reviewResult;
        }
        escalated = triage.escalated;
        if (!escalated) {
            console.warn("All light triage models failed or were unavailable. Falling back directly to heavy models...");
        }
    }

    // Phase 2: Deep review with heavy reasoning models
    console.log("Attempting review with heavy reasoning models...");
    const heavyResult = await runTwoRoundReviewPool(HEAVY_MODELS, basePrompt, loadedFiles, "HEAVY_INVESTIGATE", "heavy");
    if (heavyResult) {
        return heavyResult;
    }

    // Phase 3: Emergency fallback queue with light models
    console.log("All heavy models failed. Falling back to light models with file context investigation as emergency backup...");
    const emergencyResult = await runTwoRoundReviewPool(LIGHT_MODELS, basePrompt, loadedFiles, "INVESTIGATE", "emergency light");
    if (emergencyResult) {
        return emergencyResult;
    }

    throw new Error("All review models in all tiers failed.");
}

// ============================================================================
// 7. ARCHITECTURE CONTEXT FILE (docs/PROJECT_CONTEXT.md) UPDATER
// ============================================================================

function countNonEmptyLines(text) {
    return text.split("\n").filter((line) => line.trim().length > 0).length;
}

function computeTodayHeadingSuffix(currentContext, today) {
    if (!currentContext.includes(`## Update ${today}`)) return "";

    const escapedDate = today.replace(/-/g, "\\-");
    const regex = new RegExp(`^## Update ${escapedDate} \\((\\d+)\\)`, "gm");
    let maxNumber = 1;
    let match;

    while ((match = regex.exec(currentContext)) !== null) {
        maxNumber = Math.max(maxNumber, parseInt(match[1], 10));
    }

    return ` (${maxNumber + 1})`;
}

function buildContextSystemInstruction(needsConsolidation, today) {
    if (needsConsolidation) {
        return `
You are a software architecture documentation assistant for the Bifrost project.
The existing 'docs/PROJECT_CONTEXT.md' has grown large and is now in CONSOLIDATION mode.

Rules:
1. Return EXACTLY one of:
   - [NO_CHANGES] reason: <one specific sentence citing what you inspected>
     if BOTH of these are true:
     a) The PR ONLY contains bugfixes, refactoring, documentation, tests, minor UI tweaks, or implementation that strictly follows patterns already documented in this file; AND
     b) No factual contradiction exists between the existing document and the code in this PR.
   - A new/updated section otherwise.

   IMPORTANT — contradiction rule: If the existing document describes a pattern, module, endpoint, or behaviour that the PR's code demonstrably does NOT use (e.g. the document claims a SessionRefresh bitmask mechanism, but the PR uses plain Observable subscriptions), you MUST return a minimal section that corrects the contradiction. Do not return [NO_CHANGES] in this case.

   The "reason:" field MUST cite the specific sections or facts you compared. Vague reasons like "fits within existing architecture" are invalid and will be rejected.
2. Otherwise, output the COMPLETE consolidated Markdown file.
3. You MAY merge duplicate or overlapping sections, remove outdated entries, and reorder for clarity. The goal is a clean, accurate, high-level architecture document.
4. You MUST NOT lose factual information: every architecture concept, module, endpoint, dependency rule, and integration that is still true must remain present — either in its original form or in a clearly equivalent consolidated form.
5. Write 100% in English without markdown code blocks (\`\`\`markdown ... \`\`\`).
6. Maintain high-level architectural value. Do NOT log commit histories or small implementation details.
`;
    }

    return `
You are a software architecture documentation assistant for the Bifrost project.
The existing 'docs/PROJECT_CONTEXT.md' is APPEND-ONLY. You must NEVER rewrite, reorder, or remove existing content — only append a new section at the very end.

Rules:
1. Return EXACTLY one of:
   - [NO_CHANGES] reason: <one specific sentence citing what you inspected>
     if BOTH of these are true:
     a) The PR ONLY contains bugfixes, refactoring, documentation, tests, minor UI tweaks, or implementation that strictly follows patterns already documented in this file; AND
     b) No factual contradiction exists between the existing document and the code in this PR.
   - A new/updated section otherwise.

   IMPORTANT — contradiction rule: If the existing document describes a pattern, module, endpoint, or behaviour that the PR's code demonstrably does NOT use (e.g. the document claims a SessionRefresh bitmask mechanism, but the PR uses plain Observable subscriptions), you MUST return a minimal section that corrects the contradiction. Do not return [NO_CHANGES] in this case.

   The "reason:" field MUST cite the specific sections or facts you compared. Vague reasons like "fits within existing architecture" are invalid and will be rejected.
2. Otherwise, output ONLY the new Markdown section to be appended. Do NOT include any of the existing content. Do NOT wrap the output in code blocks.
   IMPORTANT: You MAY read the existing sections above as reference to avoid duplicating facts, but you MUST NOT modify, reorder, or remove any of them. Only add genuinely new or changed facts.
3. The new section MUST begin with a level-2 heading in EXACTLY this form: ## Update ${today}
   Do NOT add a PR reference, PR number, topic, or any placeholder text to the heading.
4. Apply this test to EVERY bullet BEFORE including it:
   "Would this fact help me review a FUTURE, unrelated PR in this codebase?"
   If the answer is no, OMIT it. When in doubt, lean towards omitting.

   DO NOT include:
   - Refactorings, renames, or internal code cleanups
   - Bug fixes and their details
   - Test additions or test infrastructure
   - Individual DTO field names, parameter names, or endpoint payload shapes
   - Database column names, index names, or migration internals (unless architecturally significant)
   - Anything already covered by the existing sections above

   List ONLY the most important new or changed architectural facts. Keep it CONCISE:
   - Between 5 and 10 bullet points maximum.
   - NO sub-bullets. If a topic needs more detail, use a single bullet with a short sentence.
   - Do NOT copy implementation details from the diff; summarise at the architecture level.
5. Write 100% in English.
6. Later sections override earlier sections when facts conflict. This is expected and intentional — do NOT try to resolve conflicts.
`;
}

function prepareUpdatedContextContent(currentContext, cleanedResponse, needsConsolidation, today, usedModel) {
    if (needsConsolidation) {
        const oldLines = countNonEmptyLines(currentContext);
        const newLines = countNonEmptyLines(cleanedResponse);
        const retentionRatio = oldLines > 0 ? newLines / oldLines : 1;

        if (retentionRatio < LIMITS.contextConsolidationMinRatio) {
            const lostPercent = Math.round((1 - retentionRatio) * 100);
            console.warn(`⚡ Consolidation shrank content by ${lostPercent}% (${oldLines} -> ${newLines} non-empty lines). Skipping commit to avoid data loss.`);
            return null;
        }

        if (cleanedResponse === currentContext.trim()) {
            console.log(`[${usedModel}] Consolidation produced no change. Skipping.`);
            return null;
        }

        return {
            newFileContent: cleanedResponse + "\n",
            commitMessage: "docs: auto-consolidate PROJECT_CONTEXT.md [skip review]",
            logLabel: "consolidated",
        };
    }

    if (cleanedResponse === currentContext.trim()) {
        console.log(`[${usedModel}] Append produced no change. Skipping.`);
        return null;
    }

    const suffix = computeTodayHeadingSuffix(currentContext, today);
    const headingRegex = new RegExp(`^## Update ${today.replace(/-/g, "\\-")}$`, "m");
    const adjustedResponse = suffix
        ? cleanedResponse.replace(headingRegex, `## Update ${today}${suffix}`)
        : cleanedResponse;

    const separator = currentContext.trim().length > 0 ? "\n\n---\n\n" : "";

    return {
        newFileContent: currentContext.trimEnd() + separator + adjustedResponse + "\n",
        commitMessage: "docs: auto-append to PROJECT_CONTEXT.md [skip review]",
        logLabel: suffix ? `appended as "Update ${today}${suffix}"` : "appended",
    };
}

async function updateContextFile(diff, prBranch) {
    const currentContext = fs.existsSync(PATHS.contextFile)
        ? fs.readFileSync(PATHS.contextFile, "utf-8")
        : "";

    const nonEmptyLineCount = countNonEmptyLines(currentContext);
    const needsConsolidation = nonEmptyLineCount > LIMITS.contextConsolidationThreshold;

    if (needsConsolidation) {
        console.log(`📚 PROJECT_CONTEXT.md is large (${nonEmptyLineCount} non-empty lines > ${LIMITS.contextConsolidationThreshold}). Running consolidation mode.`);
    }

    const today = new Date().toISOString().split("T")[0];
    const systemInstruction = buildContextSystemInstruction(needsConsolidation, today);
    const prompt = `
Existing PROJECT_CONTEXT.md:
${currentContext}

PR Git Diff:
\`\`\`diff
${diff}
\`\`\`
`;

    try {
        console.log("Evaluating whether docs/PROJECT_CONTEXT.md requires updates...");
        let response = null;
        let usedModel = null;

        for (const model of [...LIGHT_MODELS, ...HEAVY_MODELS]) {
            try {
                response = await callModel(model, prompt, systemInstruction, false);
                if (response) {
                    usedModel = model.id;
                    break;
                }
            } catch (err) {
                console.warn(`Context evaluation with ${model.id} failed (${err.message}). Trying next...`);
                await sleep(1500);
            }
        }

        if (!response) {
            console.warn("Could not evaluate PROJECT_CONTEXT.md updates with available models.");
            return null;
        }

        if (response.includes("[NO_CHANGES]")) {
            console.log(`[${usedModel}] No architectural changes detected: ${response.trim()}`);
            return null;
        }

        const cleanedResponse = response
            .replace(/^```markdown\s*/i, "")
            .replace(/^```\s*/i, "")
            .replace(/```\s*$/i, "")
            .trim();

        if (!cleanedResponse) {
            console.warn("Model returned empty context update. Skipping.");
            return null;
        }

        const updatePlan = prepareUpdatedContextContent(currentContext, cleanedResponse, needsConsolidation, today, usedModel);
        if (!updatePlan) {
            return null;
        }

        execSync(`git fetch origin ${prBranch}`);
        execSync(`git checkout -B ${prBranch} FETCH_HEAD`);

        const latestContext = fs.existsSync(PATHS.contextFile)
            ? fs.readFileSync(PATHS.contextFile, "utf-8")
            : "";

        if (latestContext && latestContext !== currentContext) {
            console.warn("PROJECT_CONTEXT.md changed on disk since evaluation. Aborting to avoid clobbering concurrent updates.");
            return null;
        }

        fs.mkdirSync(path.dirname(PATHS.contextFile), {recursive: true});
        fs.writeFileSync(PATHS.contextFile, updatePlan.newFileContent, "utf-8");

        execSync("git config user.name 'github-actions[bot]'");
        execSync("git config user.email 'github-actions[bot]@users.noreply.github.com'");
        execSync("git add docs/PROJECT_CONTEXT.md");
        execSync(`git commit -m '${updatePlan.commitMessage}'`);
        execSync(`git push origin ${prBranch}`);

        console.log(`[${usedModel}] docs/PROJECT_CONTEXT.md ${updatePlan.logLabel} and committed to ${prBranch}.`);
        return execSync("git rev-parse HEAD", {encoding: "utf-8"}).trim();
    } catch (err) {
        console.warn("Could not automatically update PROJECT_CONTEXT.md:", err.message);
        return null;
    }
}

// ============================================================================
// 8. PULL REQUEST WORKFLOW & MAIN ENTRYPOINT
// ============================================================================

function checkoutPrBranch(pr) {
    try {
        console.log(`Checking out PR branch ${pr.head.ref} (${pr.head.sha})...`);
        try {
            execSync(`git fetch origin ${pr.base.ref}`, {stdio: "ignore"});
        } catch {
            // Ignore if base branch is already up-to-date
        }
        try {
            execSync(`git fetch origin ${pr.head.ref}`, {stdio: "ignore"});
        } catch {
            // Ignore if head branch is already up-to-date
        }
        execSync(`git checkout ${pr.head.sha}`, {stdio: "ignore"});
        return true;
    } catch (err) {
        console.warn(`Could not checkout PR branch locally (${err.message}). Reading disk files will use current branch.`);
        return false;
    }
}

async function fetchPrDiff(pr, checkedOut) {
    try {
        return await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}`, {
            headers: {"Accept": "application/vnd.github.v3.diff"},
        });
    } catch (err) {
        if (!err.message.includes("406") && !err.message.includes("maximum number of files")) {
            throw err;
        }

        console.warn("⚡ GitHub API diff limit exceeded (406). Falling back to local git diff...");
        const execOptions = {encoding: "utf-8", maxBuffer: LIMITS.maxGitDiffBufferBytes};

        try {
            return execSync(`git diff -M30% -l0 origin/${pr.base.ref}...${pr.head.sha}`, execOptions);
        } catch (gitErr) {
            if (gitErr.message.includes("maxBuffer")) {
                throw new Error("Local git diff exceeded maxBuffer (30 MB). Cannot compute PR diff.");
            }
            if (!checkedOut) {
                throw new Error("Local git diff fallback unavailable: PR branch was not checked out successfully.");
            }

            console.warn(`Triple-dot git diff failed (${gitErr.message}). Trying fallback git diff against HEAD...`);
            try {
                return execSync(`git diff -M30% -l0 origin/${pr.base.ref}...HEAD`, execOptions);
            } catch (headErr) {
                if (headErr.message.includes("maxBuffer")) {
                    throw new Error("Local git diff exceeded maxBuffer (30 MB). Cannot compute PR diff.");
                }
                throw headErr;
            }
        }
    }
}

async function fetchCommitHistory() {
    try {
        const commitsData = await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}/commits`);
        if (!Array.isArray(commitsData) || commitsData.length === 0) {
            return "";
        }

        return commitsData
            .map((commit) => {
                const sha = commit.sha ? commit.sha.substring(0, 7) : "";
                const msg = commit.commit?.message ? commit.commit.message.split("\n")[0].trim() : "";
                return `* ${sha}: ${msg}`;
            })
            .filter(Boolean)
            .join("\n");
    } catch (err) {
        console.warn(`Could not fetch PR commits (${err.message}). Continuing without commit history.`);
        return "";
    }
}

function buildReviewPrompt({pr, commitHistoryText, projectContext, historicalFeedback, repoFiles, reviewDiff}) {
    return `
PR Title: ${pr.title}
PR Branch: ${pr.head.ref}
PR Author: ${pr.user.login}

Commit History (Chronological):
${commitHistoryText || "No commit history available."}

Project Context (docs/PROJECT_CONTEXT.md):
${projectContext || "No additional project context provided."}

Note on Project Context format: The document is append-only. Later sections (nearer the bottom) override earlier sections when facts conflict. When reading it, treat the bottom-most statement about a given topic as the current truth.

Historical Review Feedback (threaded; author replies are indicated with ↳ Reply):
${historicalFeedback || "No previous review comments."}

Note on Historical Feedback: If an author has replied to a previous review comment explaining that a finding is intentional (e.g. documented TODO, tracked in Jira, or explicitly out of scope), treat that as resolved context and do NOT re-raise the same finding as a blocker unless new evidence contradicts the explanation.

Repository Files (Exact relative paths available for requested_files):
\`\`\`text
${repoFiles || "No files available."}
\`\`\`

Git Diff:
\`\`\`diff
${reviewDiff}
\`\`\`
`;
}

async function populateEmptyPrDescription(pr, generatedDescription) {
    if ((pr.body && pr.body.trim().length > 0) || !generatedDescription) {
        return;
    }

    await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}`, {
        method: "PATCH",
        headers: {"Content-Type": "application/json"},
        body: JSON.stringify({
            body: `### 📋 PR Beskrivelse (Autogenereret)\n\n${generatedDescription}`,
        }),
    });
}

function mapInlineComments(rawComments, reviewDiff) {
    const fileLinesMap = parseDiffLines(reviewDiff);
    const validComments = [];
    const unmatchedComments = [];

    if (!Array.isArray(rawComments)) {
        return {validComments, unmatchedComments};
    }

    for (const item of rawComments) {
        const cleanPath = cleanRepoPath(item.path);
        const line = matchSnippetToLine(fileLinesMap, cleanPath, item.snippet);

        if (line) {
            validComments.push({
                path: cleanPath,
                line,
                side: "RIGHT",
                body: item.comment,
            });
        } else {
            unmatchedComments.push(`* **${cleanPath || item.path}:** ${item.comment}`);
        }
    }

    return {validComments, unmatchedComments};
}

async function waitForPrHeadSync(expectedSha) {
    if (!expectedSha) return;

    console.log(`Waiting for GitHub PR #${ENV.prNumber} to sync new commit (${expectedSha.substring(0, 7)})...`);
    for (let attempt = 0; attempt < 6; attempt++) {
        await sleep(2000);
        try {
            const updatedPr = await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}`);
            if (updatedPr.head?.sha === expectedSha) {
                console.log("✅ GitHub PR synced with new commit.");
                return;
            }
        } catch {
            // Ignore transient poll errors
        }
    }
}

async function submitPullRequestReview({targetCommitSha, reviewEvent, finalSummary, validComments}) {
    const reviewEndpoint = `/repos/${ENV.repo}/pulls/${ENV.prNumber}/reviews`;

    // Attempt 1: Full review with inline comments anchored to targetCommitSha
    try {
        await githubFetch(reviewEndpoint, {
            method: "POST",
            headers: {"Content-Type": "application/json"},
            body: JSON.stringify({
                commit_id: targetCommitSha,
                event: reviewEvent,
                body: finalSummary,
                comments: validComments,
            }),
        });
        return;
    } catch (err) {
        console.warn(`Submitting review with inline comments failed (${err.message}). Retrying without inline comments...`);
    }

    const fallbackSummary =
        validComments.length > 0
            ? `${finalSummary}\n\n### 📝 Inline kommentarer\n` +
            validComments.map((c) => `* **\`${c.path}:${c.line}\`**: ${c.body}`).join("\n")
            : finalSummary;

    // Attempt 2: Preserve reviewEvent (e.g. APPROVE) without inline comments or strict commit_id
    try {
        await githubFetch(reviewEndpoint, {
            method: "POST",
            headers: {"Content-Type": "application/json"},
            body: JSON.stringify({
                event: reviewEvent,
                body: fallbackSummary,
            }),
        });
        return;
    } catch (fallbackErr) {
        console.warn(`Submitting '${reviewEvent}' event failed (${fallbackErr.message}). Falling back to 'COMMENT' event...`);
    }

    // Attempt 3: Last-resort plain COMMENT review
    const fallbackBody =
        reviewEvent === "APPROVE"
            ? `> **Status: ✅ Approved by AI Reviewer**\n\n${fallbackSummary}`
            : fallbackSummary;

    await githubFetch(reviewEndpoint, {
        method: "POST",
        headers: {"Content-Type": "application/json"},
        body: JSON.stringify({
            event: "COMMENT",
            body: fallbackBody,
        }),
    });
}

// ============================================================================
// MAIN PIPELINE
// ============================================================================

async function run() {
    // 1. Fetch PR metadata, diff, commit history, and prior review threads
    const pr = await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}`);
    const checkedOut = checkoutPrBranch(pr);
    const rawDiff = await fetchPrDiff(pr, checkedOut);
    const previousComments = await githubFetch(`/repos/${ENV.repo}/pulls/${ENV.prNumber}/comments`);
    const commitHistoryText = await fetchCommitHistory();
    const projectContext = fs.existsSync(PATHS.contextFile)
        ? fs.readFileSync(PATHS.contextFile, "utf-8")
        : "";

    // 2. Prepare filtered diff & execute multi-tier AI review
    const reviewDiff = filterDiff(rawDiff);
    const prompt = buildReviewPrompt({
        pr,
        commitHistoryText,
        projectContext,
        historicalFeedback: formatReviewThreads(previousComments),
        repoFiles: getRepositoryFileList(),
        reviewDiff,
    });
    const aiResult = await performReview(prompt, reviewDiff);

    // 3. Auto-fill PR description if empty & map inline comments to diff line numbers
    await populateEmptyPrDescription(pr, aiResult.pr_summary_description);
    const {validComments, unmatchedComments} = mapInlineComments(aiResult.inline_comments, reviewDiff);

    let finalSummary = aiResult.summary || "Review completed.";
    if (unmatchedComments.length > 0) {
        finalSummary += `\n\n### 💬 Yderligere bemærkninger\n${unmatchedComments.join("\n")}`;
    }

    // 4. Update architecture context file before submitting review (avoids stale approval dismissal)
    const newCommitSha = await updateContextFile(rawDiff, pr.head.ref);
    const targetCommitSha = newCommitSha || pr.head.sha;
    await waitForPrHeadSync(newCommitSha);

    // 5. Submit the final review verdict and inline comments to GitHub
    const allowedEvents = ["APPROVE", "REQUEST_CHANGES", "COMMENT"];
    const reviewEvent = allowedEvents.includes(aiResult.verdict) ? aiResult.verdict : "COMMENT";

    await submitPullRequestReview({
        targetCommitSha,
        reviewEvent,
        finalSummary,
        validComments,
    });

    console.log(`Review submitted with verdict: ${reviewEvent}`);
}

run().catch((err) => {
    console.error("Workflow failed:", err);
    process.exit(1);
});
