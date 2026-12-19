'use strict';

const yamlStudio = (() => {
    const normalize = text => text.replace(/\r\n|\r/g, '\n');

    function lines(text) {
        const result = [];
        const pattern = /([^\r\n]*)(\r\n|\r|\n|$)/g;
        for (const match of text.matchAll(pattern)) {
            if (!match[0].length) break;
            result.push({ text: match[1], ending: match[2] });
        }
        return result;
    }

    function difference(before, after, key = line => line.text + line.ending) {
        const left = lines(before);
        const right = lines(after);
        const result = [];
        let prefix = 0;
        while (prefix < left.length && prefix < right.length && key(left[prefix]) === key(right[prefix])) {
            result.push({ type: 'same', before: left[prefix], after: right[prefix], oldLine: prefix + 1, newLine: prefix + 1 });
            prefix++;
        }
        let oldEnd = left.length;
        let newEnd = right.length;
        while (oldEnd > prefix && newEnd > prefix && key(left[oldEnd - 1]) === key(right[newEnd - 1])) {
            oldEnd--;
            newEnd--;
        }
        const oldCount = oldEnd - prefix;
        const newCount = newEnd - prefix;
        const add = index => result.push({ type: 'add', after: right[index], newLine: index + 1 });
        const remove = index => result.push({ type: 'remove', before: left[index], oldLine: index + 1 });
        const same = (i, j) => result.push({ type: 'same', before: left[i], after: right[j], oldLine: i + 1, newLine: j + 1 });
        if (oldCount * newCount <= 1000000 && oldCount + newCount <= 20000) {
            const width = newCount + 1;
            const matrix = new Uint32Array((oldCount + 1) * width);
            for (let i = oldCount - 1; i >= 0; i--) {
                for (let j = newCount - 1; j >= 0; j--) {
                    const index = i * width + j;
                    matrix[index] = key(left[prefix + i]) === key(right[prefix + j]) ? 1 + matrix[index + width + 1] : Math.max(matrix[index + width], matrix[index + 1]);
                }
            }
            let i = 0;
            let j = 0;
            while (i < oldCount || j < newCount) {
                if (i < oldCount && j < newCount && key(left[prefix + i]) === key(right[prefix + j])) same(prefix + i++, prefix + j++);
                else if (i < oldCount && (j >= newCount || matrix[(i + 1) * width + j] >= matrix[i * width + j + 1])) remove(prefix + i++);
                else add(prefix + j++);
            }
        } else {
            for (let i = prefix; i < oldEnd; i++) remove(i);
            for (let j = prefix; j < newEnd; j++) add(j);
        }
        while (oldEnd < left.length && newEnd < right.length) same(oldEnd++, newEnd++);
        return result;
    }

    function reconcile(source, displayed) {
        if (normalize(source) === displayed) return source;
        const defaultEnding = lines(source).find(line => line.ending)?.ending || '\n';
        const changes = difference(source, displayed, line => line.text);
        const output = [];
        let pending = [];
        let previousEnding = defaultEnding;
        const flush = () => {
            const removed = pending.filter(change => change.type === 'remove');
            const added = pending.filter(change => change.type === 'add');
            added.forEach((change, index) => {
                const ending = change.after.ending ? removed[index]?.before.ending || previousEnding : '';
                output.push(change.after.text + ending);
                if (ending) previousEnding = ending;
            });
            pending = [];
        };
        for (const change of changes) {
            if (change.type !== 'same') { pending.push(change); continue; }
            flush();
            const ending = change.after.ending ? change.before.ending || previousEnding : '';
            output.push(change.after.text + ending);
            if (ending) previousEnding = ending;
        }
        flush();
        return output.join('');
    }

    function endingLabel(line) {
        return line.ending === '\r\n' ? 'CRLF' : line.ending === '\r' ? 'CR' : line.ending === '\n' ? 'LF' : 'EOF';
    }

    return { normalize, lines, difference, reconcile, endingLabel };
})();
