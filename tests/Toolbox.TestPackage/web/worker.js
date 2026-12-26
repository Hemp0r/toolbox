onmessage = async ({ data }) => {
    const { instance } = await WebAssembly.instantiate(data);
    postMessage(instance.exports.add(2, 3));
};
