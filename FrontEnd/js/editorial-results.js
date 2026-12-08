const editorialResult = (() => {
  const genres = {
    editorial: "Báo chí chính luận liên quan đến Đảng",
    other: "Thể loại khác",
    insufficient: "Chưa đủ dữ kiện",
  };
  const positions = { asserts: "Tác giả khẳng định", quotes: "Tác giả dẫn lại", rebuts: "Tác giả phản bác" };
  const levels = { aligned: "Phù hợp với căn cứ", context: "Cần làm rõ ngữ cảnh", review: "Cần người duyệt xem xét" };
  const percent = new Intl.NumberFormat("vi-VN", { maximumFractionDigits: 2 });

  function el(tag, text, className) {
    const item = document.createElement(tag);
    if (text !== undefined) item.textContent = text;
    if (className) item.className = className;
    return item;
  }

  function sourceLink(source, text = source.title) {
    let url;
    try { url = new URL(source.url); } catch { return el("span", text); }
    if (!["http:", "https:"].includes(url.protocol)) return el("span", text);
    const link = el("a", text, "source-link");
    link.href = url.href;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    return link;
  }

  function details(parent, title, open, render) {
    const section = el("details");
    section.open = open;
    const content = el("div", undefined, "details-body");
    render(content);
    section.append(el("summary", title), content);
    parent.append(section);
  }

  function field(element, label, value) {
    if (!value) return;
    const row = el("p");
    row.append(el("strong", label), el("br"), el("span", value, "line-text"));
    element.append(row);
  }

  function evidence(parent, label, quote, warning = false) {
    const item = el("div", undefined, warning ? "evidence warning" : "evidence");
    item.append(el("strong", label), el("blockquote", quote));
    parent.append(item);
    return item;
  }

  function sourceReference(element, source, firstLine, lastLine, emphasizeTitle = false) {
    const row = el("p");
    const title = sourceLink(source);
    if (emphasizeTitle) {
      title.replaceChildren(el("strong", title.textContent));
      row.append("Tài liệu nguồn: ");
    }
    row.append(title, document.createTextNode(` · dòng ${firstLine}–${lastLine}`));
    element.append(row);
  }

  function metric(label, value, limit, warning) {
    const item = el("div", undefined, warning ? "metric warning" : "metric");
    const formatted = value === null ? "Chưa có dữ liệu" : `${percent.format(value)}%`;
    item.append(el("span", label), el("strong", formatted),
      el("span", `${warning ? "Vượt ngưỡng" : "Ngưỡng"} ${percent.format(limit)}%`));
    return item;
  }

  function showOverlap(parent, overlap) {
    const metrics = el("div", undefined, "metrics");
    const thresholds = overlap.thresholds;
    metrics.append(
      metric("Trích dẫn có ghi nguồn", overlap.citedPercent, thresholds.citedPercent, overlap.citedWarning),
      metric("Trùng lặp chưa thấy ghi nguồn", overlap.uncreditedPercent, thresholds.uncreditedPercent, overlap.uncreditedWarning)
    );
    parent.append(metrics);
    parent.append(el("p", `Đối chiếu ${overlap.wordCount} từ với ${overlap.sourceCount} tài liệu trong kho. Mỗi chuỗi trùng gồm ít nhất 8 từ liên tiếp.`, "result-note"));
    if (!overlap.sourceCount) parent.append(el("p", "Kho chưa có tài liệu để kiểm tra trùng lặp.", "result-note"));
    if (overlap.searchIncomplete) parent.append(el("p", "Việc đối chiếu dừng ở giới hạn xử lý. Tỷ lệ trùng lặp có thể thấp hơn thực tế.", "result-note"));
    if (overlap.resultsLimited) parent.append(el("p", "Báo cáo đã lưu chỉ chứa một phần kết quả. Thẩm định lại để xem đầy đủ các đoạn trùng.", "result-note"));

    overlap.citations.forEach((item) => {
      const row = evidence(parent, "Trích dẫn có ghi nguồn trong bài", item.quote);
      field(row, "Dấu dẫn nguồn", item.marker);
    });
    const matches = overlap.matches;
    if (!matches.length) {
      if (overlap.sourceCount) parent.append(el("p", "Chưa tìm thấy chuỗi trùng trong phạm vi kho đã đối chiếu.", "result-note"));
      return;
    }

    const count = el("p", undefined, "result-note");
    count.setAttribute("role", "status");
    const more = el("button", "Xem thêm", "small-button");
    more.type = "button";
    parent.append(count, more);
    let shown = 0;
    function showNext() {
      const fragment = document.createDocumentFragment();
      const next = matches.slice(shown, shown + 10);
      for (const item of next) {
        const row = evidence(fragment, item.citation ? "Đoạn trùng có ghi nguồn" : "Đoạn trùng chưa thấy ghi nguồn", item.quote);
        sourceReference(row, item.source, item.sourceFirstLine, item.sourceLastLine, true);
        field(row, "Đoạn trong nguồn", item.sourceQuote);
        field(row, "Dấu dẫn nguồn", item.citation);
      }
      const first = fragment.firstElementChild;
      more.before(fragment);
      shown += next.length;
      count.textContent = `Đã hiển thị ${shown}/${matches.length} đoạn trùng.`;
      if (shown === matches.length) {
        if (first && document.activeElement === more) {
          first.tabIndex = -1;
          first.focus();
        }
        more.hidden = true;
      }
    }
    more.addEventListener("click", showNext);
    showNext();
  }

  function showReview(parent, report) {
    parent.append(el("p", report.fileName, "message-text"));
    if (report.reviewedAsWhole)
      parent.append(el("p", "Không xác định được ranh giới từng bài. Báo cáo này thẩm định toàn bộ tệp.", "result-note"));
    report.articles.forEach((article) => {
      const card = el("article", undefined, "article");
      const header = el("header");
      header.append(el("h3", article.title || "Bài viết"), el("p", `Dòng ${article.startLine}–${article.endLine}`, "result-note"));
      card.append(header);

      details(card, "Nhận diện thể loại", true, (body) => {
        field(body, genres[article.genre] || "Chưa đủ dữ kiện", article.genreReason);
      });
      details(card, "Tóm tắt", article.genre !== "insufficient", (body) => {
        field(body, "Chủ đề", article.topic);
        if (article.summary) body.append(el("p", article.summary, "line-text"));
        if (article.arguments.length) {
          const list = el("ul");
          article.arguments.forEach((argument) => list.append(el("li", argument)));
          body.append(el("strong", "Luận điểm nổi bật"), list);
        }
        field(body, "Thông điệp", article.message);
        if (!article.summary) body.append(el("p", "Chưa đủ nội dung để tóm tắt.", "result-note"));
      });
      details(card, "Tư tưởng và quan điểm", false, (body) => {
        article.positions.forEach((item) => {
          const row = evidence(body, positions[item.kind] || "Quan điểm", item.quote);
          field(row, "Nhận xét", item.explanation);
        });
        article.wording.forEach((item) => {
          const row = evidence(body, `Từ ngữ có thể làm đổi nghĩa · “${item.term}”`, item.quote);
          field(row, "Tác động tới ý nghĩa", item.impact);
        });
        if (!article.positions.length && !article.wording.length)
          body.append(el("p", "Chưa xác định được quan điểm hoặc từ ngữ cần lưu ý.", "result-note"));
      });
      details(card, "Đối chiếu tính đảng", article.comparisons.some((item) => item.level === "review"), (body) => {
        if (!article.comparisons.length) {
          const note = article.genre === "insufficient" ? "Chưa đủ nội dung để đối chiếu." :
            report.officialPassagesUsed ? "Các đoạn tra cứu chưa đủ căn cứ đối chiếu bài này." :
              "Chưa tìm được đoạn văn kiện trong kho để đối chiếu.";
          body.append(el("p", note, "result-note"));
        }
        article.comparisons.forEach((item) => {
          const row = evidence(body, levels[item.level] || "Nhận xét", item.quote, item.level === "review");
          field(row, "Ngữ cảnh", item.context);
          field(row, "Nhận xét", item.reason);
          sourceReference(row, item.basis.source, item.basis.firstLine, item.basis.lastLine);
          field(row, "Căn cứ đối chiếu", item.basis.text);
        });
      });
      details(card, "Đánh giá tính chiến đấu", false, (body) => {
        const combat = article.combat;
        if (!combat) {
          body.append(el("p", "Chưa đủ dữ kiện để đánh giá.", "result-note"));
          return;
        }
        field(body, "Vấn đề phản biện", combat.issue);
        field(body, "Phản bác trực tiếp", combat.rebuttal);
        field(body, "Lý lẽ và dẫn chứng", combat.evidence);
        for (const [label, items] of [["Đoạn thể hiện tốt", combat.strong], ["Đoạn còn yếu", combat.weak]]) {
          items.forEach((item) => {
            const row = evidence(body, label, item.quote);
            field(row, "Nhận xét", item.comment);
          });
        }
      });
      details(card, "Sao chép và tỷ lệ trích dẫn", true, (body) => showOverlap(body, article.overlap));
      parent.append(card);
    });
  }

  function appendAnswerLine(parent, text) {
    let offset = 0;
    for (const match of text.matchAll(/\\([*\\])|\*\*([^*\n]+)\*\*|\*([^*\n]+)\*/g)) {
      const [token, escaped, bold, italic] = match;
      parent.append(document.createTextNode(text.slice(offset, match.index)));
      parent.append(escaped ? document.createTextNode(escaped) : el(bold ? "strong" : "em", bold ?? italic));
      offset = match.index + token.length;
    }
    parent.append(document.createTextNode(text.slice(offset)));
  }

  function renderAnswer(text) {
    const body = el("div", undefined, "answer-body");
    let paragraph = null;
    let list = null;
    for (const rawLine of text.split(/\r\n|\n|\r/)) {
      const line = rawLine.trim();
      if (!line) {
        paragraph = null;
        list = null;
        continue;
      }
      const heading = line.match(/^#{1,6}\s+(.+)$/);
      const bullet = line.match(/^(?:[-+*]|(\d{1,4})[.)])\s+(.+)$/);
      if (heading) {
        paragraph = null;
        list = null;
        const title = el("h3");
        appendAnswerLine(title, heading[1]);
        body.append(title);
      } else if (bullet) {
        paragraph = null;
        const type = bullet[1] ? "ol" : "ul";
        if (list?.localName !== type) {
          list = el(type);
          if (bullet[1]) list.start = Number(bullet[1]);
          body.append(list);
        }
        const item = el("li");
        appendAnswerLine(item, bullet[2]);
        list.append(item);
      } else {
        list = null;
        if (paragraph) {
          paragraph.append(el("br"));
        } else {
          paragraph = el("p");
          body.append(paragraph);
        }
        appendAnswerLine(paragraph, line);
      }
    }
    return body;
  }

  function showChat(parent, response) {
    parent.append(renderAnswer(response.answer));
    if (response.draftExcerpts?.length) {
      details(parent, `Đoạn trích từ bài viết của bạn · ${response.document.fileName}`, true, (body) => {
        response.draftExcerpts.forEach((excerpt) => {
          const lines = excerpt.firstLine === excerpt.lastLine ? excerpt.firstLine : `${excerpt.firstLine}–${excerpt.lastLine}`;
          evidence(body, `Dòng ${lines} trong bài viết`, excerpt.text);
        });
      });
    }
    if (!response.sources.length) return;
    details(parent, "Nguồn tham khảo được dẫn", true, (body) => {
      response.sources.forEach((passage) => {
        const item = evidence(body, `[${passage.id}] ${passage.source.title}`, passage.text);
        sourceReference(item, passage.source, passage.firstLine, passage.lastLine);
      });
    });
  }

  return { el, showChat, showReview, sourceLink };
})();
