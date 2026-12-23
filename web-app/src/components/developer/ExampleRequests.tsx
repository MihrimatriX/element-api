import { useState } from "react";
import { ChipGroup } from "@/components/ui/chip-group";
import type { PlaygroundEndpoint } from "./endpoints";
import { LiveRequest } from "./LiveRequest";

interface ExampleRequestsProps {
  /** Accessible name of the example switcher. */
  label: string;
  examples: readonly PlaygroundEndpoint[];
}

/** Chips that switch one request console between related examples, with a note on what each one shows. */
export function ExampleRequests({ label, examples }: ExampleRequestsProps) {
  const [path, setPath] = useState(examples[0].path);
  const example = examples.find((item) => item.path === path) ?? examples[0];
  return (
    <div className="grid min-w-0 grid-cols-1 gap-4">
      <ChipGroup
        type="single"
        label={label}
        options={examples.map((item) => ({ value: item.path, label: item.label }))}
        value={path}
        onValueChange={(next) => next && setPath(next)}
      />
      <p className="max-w-prose text-[15px] leading-7 text-ink-2">{example.note}</p>
      <LiveRequest key={path} path={path} label={example.label} />
    </div>
  );
}
