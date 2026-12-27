"""Reads the procedures of README.md, so that the upgrade test runs the commands that an operator reads."""

from __future__ import annotations

import re
import textwrap
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from pathlib import Path

PROGRAMS = ("docker", "helm", "kubectl", "kyberware")


class ProcedureChanged(Exception):
    """README.md has a step that this test does not know, or no longer has one that it plays."""


@dataclass(frozen=True)
class Step:
    """One numbered step of a procedure, with the notes and the code that belong to it."""

    procedure: str
    number: int
    text: str

    @property
    def title(self) -> str:
        return re.split(r"(?<=[.:]) ", self.text.splitlines()[0], maxsplit=1)[0]

    @property
    def commands(self) -> list[str]:
        """The commands of the step: its code blocks, then the programs that its text names."""
        blocks = re.findall(r"^ *```sh\n(.*?)^ *```", self.text, re.S | re.M)
        prose = re.sub(r"^ *```.*?^ *```", "", self.text, flags=re.S | re.M)
        spans = [span for span in re.findall(r"`([^`\n]+)`", prose) if span.split()[0] in PROGRAMS and " " in span]
        return [textwrap.dedent(block).strip() for block in blocks] + spans

    def command(self, start: str) -> str:
        """The one command of the step that starts with these words."""
        found = [command for command in self.commands if command.startswith(start)]
        if len(found) != 1:
            raise ProcedureChanged(f"{self}: expected one command `{start} …`, found {found or 'none'}")
        return found[0]

    def block(self, language: str) -> str:
        """The one code block of the step in this language, for example `sql`."""
        found = re.findall(rf"^ *```{language}\n(.*?)^ *```", self.text, re.S | re.M)
        if len(found) != 1:
            raise ProcedureChanged(f"{self}: expected one block of {language}, found {len(found)}")
        return textwrap.dedent(found[0]).strip()

    def __str__(self) -> str:
        return f'README.md, "{self.procedure}", step {self.number}'


class Readme:
    def __init__(self, path: Path) -> None:
        self._text = path.read_text(encoding="utf-8").replace("\r\n", "\n")

    def steps(self, heading: str, part: str | None = None) -> list[Step]:
        """The numbered steps below a heading. `part` is a bold label in it, for example **Helm:**."""
        start = re.search(rf"^(#+) {re.escape(heading)}$", self._text, re.M)
        if start is None:
            raise ProcedureChanged(f'README.md has no section "{heading}"')
        body = self._text[start.end() :]
        end = re.search(rf"^#{{1,{len(start[1])}}} ", body, re.M)
        body = body[: end.start()] if end else body
        if part is not None:
            label = re.search(rf"^\*\*{re.escape(part)}:\*\*$", body, re.M)
            if label is None:
                raise ProcedureChanged(f'README.md, "{heading}", has no part "{part}"')
            body = body[label.end() :]
        texts: list[str] = []
        for line in body.splitlines():
            number = re.match(r"(\d+)\. (.*)", line)
            if number and int(number[1]) == len(texts) + 1:
                texts.append(number[2])
            elif texts and re.match(r"\S", line):
                break  # the text after the list, the next list or the next part: what belongs to a step is indented
            elif texts:
                texts[-1] += "\n" + line
        name = f"{heading}, {part}" if part else heading
        return [Step(name, number, text.strip()) for number, text in enumerate(texts, 1)]

    def step_named_in(self, step: Step, heading: str) -> Step:
        """The step of another procedure that this one names, for example "step 4 of [Upgrade a Helm Installation](…)"."""
        found, steps = re.findall(rf"step (\d+) of \[{re.escape(heading)}\]", step.text), self.steps(heading)
        if len(found) != 1 or int(found[0]) > len(steps):
            raise ProcedureChanged(f'{step} names no step of "{heading}"')
        return steps[int(found[0]) - 1]


Play = Callable[[Step], None]


def play(steps: Sequence[Step], known: Sequence[tuple[str, Play]]) -> None:
    """Does each step of the procedure. Each one must start with the words for which `known` has an action."""
    if len(steps) != len(known):
        titles = "\n".join(f"  {step.number}. {step.title}" for step in steps)
        raise ProcedureChanged(
            f'README.md, "{steps[0].procedure if steps else "?"}" has {len(steps)} steps, the upgrade test plays '
            f"{len(known)}:\n{titles}"
        )
    for step, (start, action) in zip(steps, known):
        if not step.text.startswith(start):
            raise ProcedureChanged(f"{step} starts with “{step.title}”, the upgrade test expects “{start} …”")
    for step, (_, action) in zip(steps, known):
        print(f"   step {step.number}: {step.title}", flush=True)
        action(step)
