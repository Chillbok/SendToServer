(function () {
  "use strict";

  var state = {
    root: "/",
    path: null,
    authRequired: false,
    source: null,
    loadSequence: 0,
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
      elements.logout.hidden = !config.authRequired;
      elements.pathInput.placeholder = config.root;
      navigate(startupPath(), false);
    })
    .catch(function () {
      showError("설정을 불러오지 못했습니다. 서버가 실행 중인지 확인하세요.");
    });
})();
