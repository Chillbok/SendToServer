(function () {
  "use strict";

  var state = {
    root: "/",
    path: null,
    authRequired: false,
    source: null,
    loadSequence: 0,
    maxUploadBytes: 0,
  };

  var uploadState = {
    items: [],
    active: false,
    sequence: 0,
  };

  var elements = {
    serverInfo: document.getElementById("server-info"),
    liveStatus: document.getElementById("live-status"),
    breadcrumb: document.getElementById("breadcrumb"),
    pathForm: document.getElementById("path-form"),
    pathInput: document.getElementById("path-input"),
    error: document.getElementById("error"),
    entryCount: document.getElementById("entry-count"),
    updatedAt: document.getElementById("updated-at"),
    entries: document.getElementById("entries"),
    empty: document.getElementById("empty"),
    refresh: document.getElementById("refresh"),
    logout: document.getElementById("logout"),
    pickFiles: document.getElementById("pick-files"),
    fileInput: document.getElementById("file-input"),
    uploadPanel: document.getElementById("upload-panel"),
    uploadList: document.getElementById("upload-list"),
    uploadSummary: document.getElementById("upload-summary"),
    clearUploads: document.getElementById("clear-uploads"),
    dropOverlay: document.getElementById("drop-overlay"),
    tableWrap: document.getElementById("table-wrap"),
  };

  var timeFormatter = new Intl.DateTimeFormat("ko-KR", {
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
  });

  function formatSize(bytes) {
    if (!Number.isFinite(bytes) || bytes < 0) return "-";
    if (bytes < 1024) return bytes + " B";
    var units = ["KB", "MB", "GB", "TB", "PB"];
    var value = bytes / 1024;
    var index = 0;
    while (value >= 1024 && index < units.length - 1) {
      value /= 1024;
      index += 1;
    }
    return (value >= 10 ? value.toFixed(1) : value.toFixed(2)) + " " + units[index];
  }

  function formatTime(value) {
    var date = new Date(value);
    if (Number.isNaN(date.getTime())) return "-";
    return timeFormatter.format(date);
  }

  function showError(message) {
    elements.error.textContent = message;
    elements.error.hidden = false;
  }

  function clearError() {
    elements.error.hidden = true;
    elements.error.textContent = "";
  }

  function setLive(connected, text) {
    elements.liveStatus.textContent = text;
    elements.liveStatus.className = "status " + (connected ? "status-live" : "status-wait");
  }

  function updateBrowserUrl(path, push) {
    var url = "/?path=" + encodeURIComponent(path);
    if (push) {
      history.pushState({ path: path }, "", url);
    } else {
      history.replaceState({ path: path }, "", url);
    }
  }

  function navigate(path, push) {
    if (typeof path !== "string" || path.charAt(0) !== "/") return;
    if (state.path === path && state.source) {
      load(path);
      return;
    }
    state.path = path;
    elements.pathInput.value = path;
    updateBrowserUrl(path, push !== false);
    clearError();
    load(path);
    connect(path);
  }

  function load(path) {
    var sequence = ++state.loadSequence;
    var url = "/api/list?path=" + encodeURIComponent(path);

    fetch(url, { headers: { Accept: "application/json" } })
      .then(function (response) {
        if (response.status === 401) {
          window.location.href = "/login.html";
          return null;
        }
        return response.json().catch(function () { return null; }).then(function (body) {
          return { response: response, body: body };
        });
      })
      .then(function (result) {
        if (!result || sequence !== state.loadSequence) return;
        if (!result.response.ok) {
          showError((result.body && result.body.error) || "목록을 불러오지 못했습니다.");
          return;
        }
        clearError();
        render(result.body);
      })
      .catch(function () {
        if (sequence === state.loadSequence) {
          showError("서버에 연결할 수 없습니다. 네트워크 상태를 확인하세요.");
        }
      });
  }

  function connect(path) {
    if (state.source) {
      state.source.close();
      state.source = null;
    }

    setLive(false, "실시간 연결 중...");
    var source = new EventSource("/api/events?path=" + encodeURIComponent(path));
    state.source = source;

    source.addEventListener("listing", function (event) {
      if (state.path !== path) return;
      var data;
      try {
        data = JSON.parse(event.data);
      } catch (error) {
        return;
      }
      if (data.path !== path) return;
      clearError();
      render(data);
      setLive(true, "실시간 연결됨");
    });

    source.addEventListener("stream-error", function (event) {
      if (state.path !== path) return;
      var data;
      try {
        data = JSON.parse(event.data);
      } catch (error) {
        data = null;
      }
      showError((data && data.error) || "실시간 갱신 중 오류가 발생했습니다.");
      setLive(false, "갱신 오류");
    });

    source.onerror = function () {
      if (state.path !== path) return;
      setLive(false, "재연결 중...");
    };
  }

  function renderBreadcrumb(data) {
    var fragment = document.createDocumentFragment();
    var rootButton = document.createElement("button");
    rootButton.type = "button";
    rootButton.className = "crumb";
    rootButton.textContent = state.root === "/" ? "/" : state.root;
    rootButton.addEventListener("click", function () { navigate(data.root); });
    fragment.appendChild(rootButton);

    var display = data.displayPath === "/" ? "" : data.displayPath;
    var parts = display.split("/").filter(function (part) { return part.length > 0; });
    var accumulated = data.root === "/" ? "" : data.root;

    parts.forEach(function (part) {
      accumulated += "/" + part;
      var separator = document.createElement("span");
      separator.className = "crumb-sep";
      separator.textContent = "/";
      fragment.appendChild(separator);

      var button = document.createElement("button");
      button.type = "button";
      button.className = "crumb";
      button.textContent = part;
      var target = accumulated;
      button.addEventListener("click", function () { navigate(target); });
      fragment.appendChild(button);
    });

    elements.breadcrumb.replaceChildren(fragment);
  }

  function renderRow(entry, isParent) {
    var row = document.createElement("tr");
    var nameCell = document.createElement("td");
    var name = document.createElement("span");
    name.className = "name";
    name.textContent = isParent ? ".." : entry.name;

    if (entry.isDirectory || isParent) {
      row.className = "row-dir";
      row.tabIndex = 0;
      row.setAttribute("role", "link");
      var target = isParent ? state.path.replace(/\/[^/]+\/?$/, "") || "/" : entry.path;
      var open = function () { navigate(target); };
      row.addEventListener("click", open);
      row.addEventListener("keydown", function (event) {
        if (event.key === "Enter" || event.key === " ") {
          event.preventDefault();
          open();
        }
      });
      name.classList.add("dir-name");
    }

    nameCell.appendChild(name);
    row.appendChild(nameCell);

    var typeCell = document.createElement("td");
    var badge = document.createElement("span");
    badge.className = "badge";
    if (isParent) {
      badge.textContent = "UP";
      badge.classList.add("badge-dir");
    } else if (entry.isDirectory) {
      badge.textContent = entry.isSymlink ? "LINK DIR" : "DIR";
      badge.classList.add("badge-dir");
    } else if (entry.isSymlink) {
      badge.textContent = "LINK";
      badge.classList.add("badge-link");
    } else {
      badge.textContent = "FILE";
    }
    typeCell.appendChild(badge);
    row.appendChild(typeCell);

    var sizeCell = document.createElement("td");
    sizeCell.className = "num";
    sizeCell.textContent = !isParent && entry.isDirectory ? "-" : isParent ? "" : formatSize(entry.size);
    row.appendChild(sizeCell);

    var timeCell = document.createElement("td");
    timeCell.className = "time";
    timeCell.textContent = isParent ? "" : formatTime(entry.modifiedUtc);
    row.appendChild(timeCell);

    var permissionCell = document.createElement("td");
    permissionCell.className = "perm";
    permissionCell.textContent = isParent ? "" : entry.permissions;
    row.appendChild(permissionCell);

    return row;
  }

  function render(data) {
    state.path = data.path;
    state.root = data.root;
    elements.pathInput.value = data.path;
    elements.serverInfo.textContent = (state.host ? state.host + " · " : "") + "루트 " + data.root;
    renderBreadcrumb(data);

    var fragment = document.createDocumentFragment();
    if (data.parentPath) {
      fragment.appendChild(renderRow({}, true));
    }
    data.entries.forEach(function (entry) {
      fragment.appendChild(renderRow(entry, false));
    });

    elements.entries.replaceChildren(fragment);
    elements.empty.hidden = data.entries.length !== 0;
    elements.entryCount.textContent = data.entries.length + "개 항목";
    elements.updatedAt.textContent = "마지막 갱신 " + new Date().toLocaleTimeString("ko-KR", { hour12: false });
  }

  function enqueueFiles(fileList) {
    var files = Array.prototype.slice.call(fileList || []);
    if (files.length === 0) return;
    if (!state.path) {
      showError("경로를 먼저 불러온 뒤 다시 시도하세요.");
      return;
    }

    files.forEach(function (file) {
      uploadState.items.push({
        id: "u" + (++uploadState.sequence),
        file: file,
        dir: state.path,
        status: "pending",
        policy: null,
        targetName: null,
        savedName: null,
        sent: 0,
        total: file.size,
        message: "",
        xhr: null,
      });
    });

    clearError();
    renderUploads();
    pumpUploads();
  }

  function isFinished(item) {
    return item.status === "done" || item.status === "skipped" || item.status === "error";
  }

  function uploadPercent(item) {
    if (!item.total) return item.status === "done" ? 100 : 0;
    return Math.min(100, Math.floor((item.sent / item.total) * 100));
  }

  function uploadStatusText(item) {
    if (item.status === "pending") return "대기 중";
    if (item.status === "checking") return "이름 확인 중";
    if (item.status === "uploading") return uploadPercent(item) + "%";
    if (item.status === "saving") return "원격 저장 중";
    if (item.status === "conflict") return "이름 충돌";
    if (item.status === "done") return (item.savedName || item.file.name) + " 완료";
    if (item.status === "skipped") return "전송 안 함";
    return "실패";
  }

  function renderUploads() {
    var items = uploadState.items;
    elements.uploadPanel.hidden = items.length === 0;
    var finished = items.filter(isFinished).length;
    elements.uploadSummary.textContent = items.length
      ? finished + " / " + items.length + " 완료"
      : "";
    elements.clearUploads.hidden = !items.some(isFinished);

    var fragment = document.createDocumentFragment();
    items.forEach(function (item) {
      fragment.appendChild(renderUploadItem(item));
    });
    elements.uploadList.replaceChildren(fragment);
  }

  function renderUploadItem(item) {
    var row = document.createElement("div");
    row.className = "upload-item upload-" + item.status;
    row.setAttribute("data-id", item.id);

    var head = document.createElement("div");
    head.className = "upload-title";

    var name = document.createElement("span");
    name.className = "upload-name";
    name.textContent = item.file.name;
    head.appendChild(name);

    var size = document.createElement("span");
    size.className = "muted";
    size.textContent = formatSize(item.total);
    head.appendChild(size);

    var status = document.createElement("span");
    status.className = "upload-state";
    status.textContent = uploadStatusText(item);
    head.appendChild(status);
    row.appendChild(head);

    if (item.status === "uploading" || item.status === "saving" || item.status === "done") {
      var progress = document.createElement("div");
      progress.className = "progress";
      var bar = document.createElement("span");
      bar.style.width = uploadPercent(item) + "%";
      progress.appendChild(bar);
      row.appendChild(progress);
    }

    if (item.message) {
      var message = document.createElement("p");
      message.className = item.status === "conflict" ? "upload-note" : "upload-note error-note";
      message.textContent = item.message;
      row.appendChild(message);
    }

    if (item.status === "conflict") {
      row.appendChild(renderConflictControls(item));
    }

    return row;
  }

  function renderConflictControls(item) {
    var box = document.createElement("div");
    box.className = "conflict-box";

    var actions = document.createElement("div");
    actions.className = "upload-actions";

    actions.appendChild(makeButton("덮어쓰기", function () {
      resolveConflict(item, "overwrite", null);
    }));
    actions.appendChild(makeButton("자동 이름", function () {
      resolveConflict(item, "autoRename", null);
    }));
    actions.appendChild(makeButton("전송 안 함", function () {
      item.status = "skipped";
      item.message = "";
      renderUploads();
      pumpUploads();
    }));

    var newName = document.createElement("div");
    newName.className = "new-name";
    var input = document.createElement("input");
    input.type = "text";
    input.value = item.targetName || item.file.name;
    input.setAttribute("aria-label", "새 파일 이름");
    var apply = makeButton("새 이름으로 전송", function () {
      var value = input.value.trim();
      if (!value) {
        input.focus();
        return;
      }
      resolveConflict(item, "reject", value);
    });
    newName.appendChild(input);
    newName.appendChild(apply);

    box.appendChild(actions);
    box.appendChild(newName);
    return box;
  }

  function makeButton(label, handler) {
    var button = document.createElement("button");
    button.type = "button";
    button.className = "button ghost small";
    button.textContent = label;
    button.addEventListener("click", handler);
    return button;
  }

  function resolveConflict(item, policy, targetName) {
    item.policy = policy;
    item.targetName = targetName;
    item.message = "";
    item.status = "pending";
    renderUploads();
    pumpUploads();
  }

  function pumpUploads() {
    if (uploadState.active) return;
    var next = uploadState.items.filter(function (item) {
      return item.status === "pending";
    })[0];
    if (!next) return;

    uploadState.active = true;
    prepareUpload(next).then(function () {
      uploadState.active = false;
      renderUploads();
      pumpUploads();
    }, function (error) {
      uploadState.active = false;
      next.status = "error";
      next.message = (error && error.message) || "업로드에 실패했습니다.";
      renderUploads();
      pumpUploads();
    });
  }

  function prepareUpload(item) {
    if (state.maxUploadBytes > 0 && item.total > state.maxUploadBytes) {
      item.status = "error";
      item.message = "최대 업로드 크기(" + formatSize(state.maxUploadBytes) + ")를 초과했습니다.";
      return Promise.resolve();
    }

    if (item.policy) {
      return startUpload(item);
    }

    item.status = "checking";
    renderUploads();

    return checkConflicts(item.dir, [item.file.name])
      .then(function (conflicts) {
        if (conflicts.indexOf(item.file.name) !== -1) {
          item.status = "conflict";
          item.message = "같은 이름의 파일이 이미 있습니다. 처리 방법을 선택하세요.";
          return;
        }
        return startUpload(item);
      })
      .catch(function (error) {
        item.status = "error";
        item.message = error.message || "이름 확인에 실패했습니다.";
      });
  }

  function checkConflicts(directory, names) {
    return fetch("/api/upload/check", {
      method: "POST",
      headers: { "Content-Type": "application/json", Accept: "application/json" },
      body: JSON.stringify({ path: directory, names: names }),
    }).then(function (response) {
      if (response.status === 401) {
        window.location.href = "/login.html";
        return [];
      }
      return response.json().catch(function () { return {}; }).then(function (body) {
        if (!response.ok) {
          throw new Error((body && body.error) || "이름 확인에 실패했습니다.");
        }
        return body.conflicts || [];
      });
    });
  }

  function startUpload(item) {
    item.status = "uploading";
    item.sent = 0;
    item.message = "";
    renderUploads();

    var form = new FormData();
    form.append("file", item.file, item.file.name);

    var query = "path=" + encodeURIComponent(item.dir);
    if (item.policy === "overwrite") query += "&onConflict=overwrite";
    else if (item.policy === "autoRename") query += "&onConflict=autoRename";
    if (item.targetName) query += "&targetName=" + encodeURIComponent(item.targetName);

    return new Promise(function (resolve) {
      var xhr = new XMLHttpRequest();
      item.xhr = xhr;
      xhr.open("POST", "/api/upload?" + query);

      xhr.upload.onprogress = function (event) {
        if (!event.lengthComputable) return;
        item.sent = event.loaded;
        updateUploadRow(item);
      };

      xhr.upload.onload = function () {
        item.status = "saving";
        item.sent = item.total;
        updateUploadRow(item);
      };

      xhr.onload = function () {
        var body = null;
        try { body = JSON.parse(xhr.responseText); } catch (error) { body = null; }

        if (xhr.status === 201) {
          item.status = "done";
          item.savedName = (body && body.name) || item.file.name;
          item.sent = item.total;
          if (item.dir === state.path) load(state.path);
        } else if (xhr.status === 401) {
          window.location.href = "/login.html";
        } else if (xhr.status === 409) {
          item.status = "conflict";
          item.message = "같은 이름의 파일이 이미 있습니다. 처리 방법을 선택하세요.";
        } else if (xhr.status === 413) {
          item.status = "error";
          item.message = "파일이 최대 업로드 크기를 초과했습니다.";
        } else {
          item.status = "error";
          item.message = (body && body.error) || "업로드에 실패했습니다.";
        }
      };

      xhr.onerror = function () {
        item.status = "error";
        item.message = "서버에 연결할 수 없습니다.";
      };

      xhr.onloadend = function () {
        item.xhr = null;
        resolve();
      };

      xhr.send(form);
    });
  }

  function updateUploadRow(item) {
    if (!elements.uploadList) return;
    var row = elements.uploadList.querySelector('[data-id="' + item.id + '"]');
    if (!row) return;

    var bar = row.querySelector(".progress span");
    if (bar) bar.style.width = uploadPercent(item) + "%";

    var status = row.querySelector(".upload-state");
    if (status) status.textContent = uploadStatusText(item);
  }

  function hasFiles(event) {
    var types = event.dataTransfer && event.dataTransfer.types;
    if (!types) return false;
    return Array.prototype.indexOf.call(types, "Files") !== -1;
  }

  var dragDepth = 0;

  function showDropOverlay() {
    elements.dropOverlay.hidden = false;
    elements.tableWrap.classList.add("drop-active");
  }

  function hideDropOverlay() {
    dragDepth = 0;
    elements.dropOverlay.hidden = true;
    elements.tableWrap.classList.remove("drop-active");
  }

  elements.pickFiles.addEventListener("click", function () {
    elements.fileInput.click();
  });

  elements.fileInput.addEventListener("change", function () {
    enqueueFiles(elements.fileInput.files);
    elements.fileInput.value = "";
  });

  elements.clearUploads.addEventListener("click", function () {
    uploadState.items = uploadState.items.filter(function (item) {
      return !isFinished(item);
    });
    renderUploads();
  });

  window.addEventListener("dragenter", function (event) {
    if (!hasFiles(event)) return;
    event.preventDefault();
    dragDepth += 1;
    showDropOverlay();
  });

  window.addEventListener("dragover", function (event) {
    if (!hasFiles(event)) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = "copy";
  });

  window.addEventListener("dragleave", function (event) {
    if (!hasFiles(event)) return;
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) hideDropOverlay();
  });

  window.addEventListener("drop", function (event) {
    if (!hasFiles(event)) return;
    event.preventDefault();
    hideDropOverlay();
    enqueueFiles(event.dataTransfer.files);
  });

  function startupPath() {
    var requested = new URLSearchParams(window.location.search).get("path");
    return requested && requested.charAt(0) === "/" ? requested : state.root;
  }

  elements.pathForm.addEventListener("submit", function (event) {
    event.preventDefault();
    var value = elements.pathInput.value.trim();
    if (value.charAt(0) !== "/") {
      showError("절대 경로(/로 시작)를 입력하세요.");
      return;
    }
    navigate(value);
  });

  elements.refresh.addEventListener("click", function () {
    if (state.path) load(state.path);
  });

  elements.logout.addEventListener("click", function () {
    fetch("/api/logout", { method: "POST" }).finally(function () {
      window.location.href = "/login.html";
    });
  });

  window.addEventListener("popstate", function (event) {
    var path = (event.state && event.state.path) || startupPath();
    navigate(path, false);
  });

  window.addEventListener("beforeunload", function () {
    if (state.source) state.source.close();
  });

  fetch("/api/config", { headers: { Accept: "application/json" } })
    .then(function (response) {
      if (response.status === 401) {
        window.location.href = "/login.html";
        return null;
      }
      return response.json();
    })
    .then(function (config) {
      if (!config) return;
      state.root = config.root;
      state.host = config.host;
      state.authRequired = config.authRequired;
      state.maxUploadBytes = config.maxUploadBytes || 0;
      elements.logout.hidden = !config.authRequired;
      elements.pathInput.placeholder = config.root;
      navigate(startupPath(), false);
    })
    .catch(function () {
      showError("설정을 불러오지 못했습니다. 서버가 실행 중인지 확인하세요.");
    });
})();
