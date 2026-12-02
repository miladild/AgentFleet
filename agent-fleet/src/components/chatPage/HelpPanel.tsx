import { Fragment, useEffect, useState } from "react";
import { getResponse } from "../shared/apiClient";

// Small hand-rolled renderer for the usage guide's markdown subset (headings,
// bullet lists, blockquotes, paragraphs, **bold**, `code`) - avoids pulling in
// react-markdown, whose current version's types don't support React 19.
function renderInline(text: string, keyPrefix: string) {
  const parts = text.split(/(\*\*[^*]+\*\*|`[^`]+`)/g);
  return parts.map((part, i) => {
    if (part.startsWith("**") && part.endsWith("**")) {
      return <strong key={`${keyPrefix}-${i}`}>{part.slice(2, -2)}</strong>;
    }
    if (part.startsWith("`") && part.endsWith("`")) {
      return <code key={`${keyPrefix}-${i}`}>{part.slice(1, -1)}</code>;
    }
    return <Fragment key={`${keyPrefix}-${i}`}>{part}</Fragment>;
  });
}

function renderMarkdown(markdown: string) {
  const blocks = markdown.trim().split(/\n\s*\n/);
  return blocks.map((block, blockIndex) => {
    const key = `block-${blockIndex}`;
    const lines = block.split("\n");

    if (lines[0].startsWith("# ")) {
      return <h1 key={key}>{renderInline(lines[0].slice(2), key)}</h1>;
    }
    if (lines[0].startsWith("## ")) {
      return <h2 key={key}>{renderInline(lines[0].slice(3), key)}</h2>;
    }
    // Groups wrapped continuation lines (no marker) into the item/quote line
    // above them, so hand-wrapped markdown source still renders as one item.
    function groupContinuations(marker: string): string[] | null {
      if (!lines[0].startsWith(marker)) return null;
      const items: string[] = [];
      for (const line of lines) {
        if (line.startsWith(marker)) {
          items.push(line.slice(marker.length));
        } else if (line.trim() !== "" && items.length > 0) {
          items[items.length - 1] += " " + line.trim();
        }
      }
      return items;
    }

    const listItems = groupContinuations("- ");
    if (listItems) {
      return (
        <ul key={key}>
          {listItems.map((item, i) => (
            <li key={`${key}-${i}`}>{renderInline(item, `${key}-${i}`)}</li>
          ))}
        </ul>
      );
    }

    const quoteLines = groupContinuations("> ");
    if (quoteLines) {
      return (
        <blockquote key={key}>
          {quoteLines.map((line, i) => (
            <Fragment key={`${key}-${i}`}>
              {renderInline(line, `${key}-${i}`)}
              <br />
            </Fragment>
          ))}
        </blockquote>
      );
    }
    return <p key={key}>{renderInline(block, key)}</p>;
  });
}

/** The "?" button and the panel it opens with the usage guide; the guide is fetched the first time the panel opens. */
export function HelpPanel() {
  const [open, setOpen] = useState(false);
  const [guide, setGuide] = useState<string | null>(null);

  useEffect(() => {
    if (open && guide === null) {
      getResponse("/api/usage-guide")
        .then((res) => res.text())
        .then(setGuide)
        .catch(() => setGuide("Could not load the usage guide."));
    }
  }, [open, guide]);

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        title="How to use Agent Fleet"
        className="absolute top-4 left-4 rounded-full w-9 h-9 flex items-center justify-center text-sm font-medium bg-neutral-800 text-neutral-300 border border-neutral-700 hover:bg-neutral-700 transition-colors"
      >
        ?
      </button>

      {open && (
        <div
          className="fixed inset-y-0 left-0 right-[420px] z-50 flex items-center justify-center bg-black/60 p-6"
          onClick={() => setOpen(false)}
        >
          <div
            className="bg-neutral-900 text-neutral-100 rounded-lg max-w-xl w-full max-h-[80vh] overflow-y-auto p-8 usage-guide"
            onClick={(e) => e.stopPropagation()}
          >
            <button
              type="button"
              onClick={() => setOpen(false)}
              className="float-right text-neutral-400 hover:text-neutral-100"
            >
              Close
            </button>
            {guide === null ? (
              <p>Loading...</p>
            ) : (
              renderMarkdown(guide)
            )}
          </div>
        </div>
      )}
    </>
  );
}
