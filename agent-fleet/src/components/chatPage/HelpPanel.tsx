"use client";

import { Fragment, useEffect, useMemo, useState } from "react";
import { openPanel, usePanel } from "../panels/panelStore";
import { getResponse } from "../shared/apiClient";
import { Button } from "../ui/Button";
import { Sheet, SheetBody } from "../ui/Sheet";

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

/** Opens the usage guide. */
export function HelpButton({ className, iconOnly }: { className?: string; iconOnly?: boolean }) {
  return (
    <Button
      size="sm"
      variant="ghost"
      icon="help"
      iconOnly={iconOnly}
      className={className}
      aria-label={iconOnly ? "Help" : undefined}
      title="How to use Agent Fleet"
      onClick={() => openPanel("help")}
    >
      {!iconOnly && "Help"}
    </Button>
  );
}

/** The panel with the usage guide; the guide is fetched the first time the panel opens. */
export function HelpSheet() {
  const { open, zIndex, close } = usePanel("help");
  const [guide, setGuide] = useState<string | null>(null);

  useEffect(() => {
    if (open && guide === null) {
      getResponse("/api/usage-guide")
        .then((res) => res.text())
        .then(setGuide)
        .catch(() => setGuide("Could not load the usage guide."));
    }
  }, [open, guide]);

  // Parsed once per guide, not on every redraw (any panel opening or closing redraws every panel).
  const rendered = useMemo(() => (guide === null ? null : renderMarkdown(guide)), [guide]);

  return (
    <Sheet open={open} onClose={close} zIndex={zIndex} width="640px" title="How to use Agent Fleet">
      <SheetBody className="usage-guide help-guide">{rendered ?? <p>Loading...</p>}</SheetBody>
    </Sheet>
  );
}
