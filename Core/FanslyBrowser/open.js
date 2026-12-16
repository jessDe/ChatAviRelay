// activeTab grants access only when the user clicks the extension.
chrome.action.onClicked.addListener(tab => {
    chrome.windows.create({
        url: chrome.runtime.getURL("share.html?tab=" + tab.id),
        type: "popup", width: 430, height: 385
    });
});
